import { CodeLabelPipe, UtcTimePipe } from '../../core/ui';
import {
  afterNextRender,
  Component,
  DestroyRef,
  ElementRef,
  effect,
  inject,
  Injector,
  input,
  output,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { Observable, Subscription, timeout } from 'rxjs';
import { SessionService } from '../../core/session';
import { CommercialFormDraft, textFields } from './commercial-form-draft';
import { guidPattern } from '../../core/contracts';
interface Artifact {
  id: string;
  quotationId: string | null;
  kind: string;
  templateVersion: string;
  profileVersion: string;
  fileName: string;
  contentType: string;
  sha256: string;
  createdAt: string;
}
interface LetterTerms {
  status: 'NOT_GENERATED' | 'GENERATED' | 'PARTNER_AUTHORIZED' | 'DISPATCHED' | 'SIGNED_PDF_PENDING' | 'ACCEPTED' | 'STALE';
  documentId: string | null;
  documentSha256: string | null;
  authorizationEvidenceId: string | null;
  authorizedAt: string | null;
  dispatchRecordId: string | null;
  recipientName: string | null;
  recipientEmail: string | null;
  recipientAuthorityBasis: string | null;
  dispatchedAt: string | null;
  dispatchChannel: 'EMAIL' | 'SIGNED_LETTER' | 'IN_PERSON' | 'PHONE' | null;
  dispatchEvidenceReference: string | null;
  acceptanceEvidenceId: string | null;
  acceptedAt: string | null;
  channel: 'EMAIL' | 'SIGNED_LETTER' | 'IN_PERSON' | 'PHONE' | null;
  evidenceReference: string | null;
  blocker: string | null;
  canRecordAuthorization: boolean;
  canRecordDispatch: boolean;
  canRecordAcceptance: boolean;
  signedPdfEvidence: SignedPdfCandidate[] | null;
  canUploadSignedPdf: boolean;
  canVerifySignedPdf: boolean;
}
interface SignedPdfCandidate {
  id: string;
  fileName: string;
  sha256: string;
  uploadedAt: string;
  uploadedByUserId: string;
  verifiedByUserId: string | null;
  verifiedAt: string | null;
  verificationReason: string | null;
}
interface DocumentFocusOrigin {
  element: HTMLButtonElement;
  interaction: number;
  owner: string;
}
interface Workspace {
  proposalId: string;
  quotationId: string | null;
  profileVersion: string | null;
  firmName: string | null;
  history: string | null;
  credentials: string | null;
  methodology: string | null;
  commonBlockers: string[];
  quotationBlockers?: string[] | null;
  letterBlockers: string[];
  tenderBlockers: string[];
  documents: Artifact[];
  terms: LetterTerms;
}
function decodeLetterTerms(value: unknown): LetterTerms {
  if (!value || typeof value !== 'object') throw new Error('Unsupported engagement terms state');
  const v = value as Record<string, unknown>;
  const nullableId = (x: unknown) => x === null || (typeof x === 'string' && guidPattern.test(x));
  const nullableText = (x: unknown, max: number) => x === null || (typeof x === 'string' && x.length <= max);
  const nullableInstant = (x: unknown) => x === null ||
    (typeof x === 'string' && Number.isFinite(Date.parse(x)));
  if (
    !['NOT_GENERATED', 'GENERATED', 'PARTNER_AUTHORIZED', 'DISPATCHED', 'SIGNED_PDF_PENDING', 'ACCEPTED', 'STALE'].includes(String(v['status'])) ||
    !['documentId', 'authorizationEvidenceId', 'dispatchRecordId', 'acceptanceEvidenceId'].every(k => nullableId(v[k])) ||
    !(v['documentSha256'] === null || (typeof v['documentSha256'] === 'string' && /^[a-f0-9]{64}$/i.test(v['documentSha256']))) ||
    !['authorizedAt', 'dispatchedAt', 'acceptedAt'].every(k => nullableInstant(v[k])) ||
    !['recipientName', 'recipientEmail', 'recipientAuthorityBasis', 'dispatchEvidenceReference', 'evidenceReference', 'blocker'].every(k =>
      nullableText(v[k], k === 'evidenceReference' || k === 'dispatchEvidenceReference' || k === 'blocker' ? 2000 : 1000)) ||
    !(v['channel'] === null || ['EMAIL', 'SIGNED_LETTER', 'IN_PERSON', 'PHONE'].includes(String(v['channel']))) ||
    !(v['dispatchChannel'] === null || ['EMAIL', 'SIGNED_LETTER', 'IN_PERSON', 'PHONE'].includes(String(v['dispatchChannel']))) ||
    !['canRecordAuthorization', 'canRecordDispatch', 'canRecordAcceptance', 'canUploadSignedPdf', 'canVerifySignedPdf'].every(k => typeof v[k] === 'boolean') ||
    !(v['signedPdfEvidence'] === null || v['signedPdfEvidence'] === undefined ||
      (Array.isArray(v['signedPdfEvidence']) && v['signedPdfEvidence'].length <= 20 &&
       v['signedPdfEvidence'].every((candidate: unknown) => {
         if (!candidate || typeof candidate !== 'object') return false;
         const c = candidate as Record<string, unknown>;
         return typeof c['id'] === 'string' && guidPattern.test(c['id']) &&
           typeof c['fileName'] === 'string' && c['fileName'].length > 0 && c['fileName'].length <= 255 &&
           typeof c['sha256'] === 'string' && /^[a-f0-9]{64}$/i.test(c['sha256']) &&
           typeof c['uploadedAt'] === 'string' && Number.isFinite(Date.parse(c['uploadedAt'])) &&
           typeof c['uploadedByUserId'] === 'string' && guidPattern.test(c['uploadedByUserId']) &&
           (c['verifiedByUserId'] === null || (typeof c['verifiedByUserId'] === 'string' && guidPattern.test(c['verifiedByUserId']))) &&
           (c['verifiedAt'] === null || (typeof c['verifiedAt'] === 'string' && Number.isFinite(Date.parse(c['verifiedAt'])))) &&
           (c['verificationReason'] === null || (typeof c['verificationReason'] === 'string' && c['verificationReason'].length <= 2000));
       })))
  ) throw new Error('Unsupported engagement terms state');
  return v as unknown as LetterTerms;
}
export function decodeDocuments(value: unknown): Workspace {
  if (!value || typeof value !== 'object') throw new Error('Unsupported document workspace');
  const v = value as Record<string, unknown>;
  if (
    typeof v['proposalId'] !== 'string' ||
    !guidPattern.test(v['proposalId']) ||
    !(
      v['quotationId'] === null ||
      (typeof v['quotationId'] === 'string' && guidPattern.test(v['quotationId']))
    ) ||
    !(
      v['profileVersion'] === null ||
      (typeof v['profileVersion'] === 'string' && /^\d{1,19}$/.test(v['profileVersion']))
    ) ||
    !['firmName', 'history', 'credentials', 'methodology'].every(
      (k) => v[k] === null || typeof v[k] === 'string',
    ) ||
    !['commonBlockers', 'letterBlockers', 'tenderBlockers'].every(
      (k) =>
        Array.isArray(v[k]) &&
        (v[k] as unknown[]).length <= 20 &&
        (v[k] as unknown[]).every((x) => typeof x === 'string'),
    ) ||
    !(v['quotationBlockers'] === undefined || v['quotationBlockers'] === null ||
      (Array.isArray(v['quotationBlockers']) && v['quotationBlockers'].length <= 20 &&
       v['quotationBlockers'].every((item: unknown) => typeof item === 'string'))) ||
    !Array.isArray(v['documents']) ||
    v['documents'].length > 100 ||
    !v['terms'] || typeof v['terms'] !== 'object'
  )
    throw new Error('Unsupported document workspace');
  for (const d of v['documents']) {
    if (
      !d ||
      typeof d.id !== 'string' ||
      !guidPattern.test(d.id) ||
      !(
        d.quotationId === null ||
        (typeof d.quotationId === 'string' && guidPattern.test(d.quotationId))
      ) ||
      !['kind', 'templateVersion', 'fileName', 'contentType', 'createdAt', 'profileVersion'].every(
        (k) => typeof d[k] === 'string',
      ) ||
      !/^\d{1,19}$/.test(d.profileVersion) ||
      typeof d.sha256 !== 'string' ||
      !/^[a-f0-9]{64}$/i.test(d.sha256)
    )
      throw new Error('Unsupported artifact');
  }
  decodeLetterTerms(v['terms']);
  return v as unknown as Workspace;
}
function localDateTimeNow(): string {
  const date = new Date(Date.now() - new Date().getTimezoneOffset() * 60000);
  return date.toISOString().slice(0, 16);
}
@Component({
  selector: 'audit-commercial-documents',
  imports: [CodeLabelPipe, FormsModule, MatButtonModule, MatProgressBarModule, UtcTimePipe],
  host: {
    '(document:pointerdown)': 'recordFocusInteraction()',
    '(document:keydown)': 'recordFocusInteraction()',
  },
  styles: `
    .document-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 18rem), 1fr)); gap: 1rem; margin-block: 1rem; }
    article { min-width: 0; border: 1px solid var(--as-line); border-radius: var(--as-radius-md); padding: 1rem; }
    article h3 { margin-top: 0; }
    article ul:empty { display: none; }
    .document-tender { grid-column: 1 / -1; }
    .document-tender label { display: grid; gap: .375rem; margin-block: .75rem; }
    .terms-workflow { margin-block-start: 1rem; padding-block-start: 1rem; border-top: 1px solid var(--as-line); }
    .terms-workflow label { display: grid; gap: .375rem; margin-block: .75rem; }
    .terms-workflow label.checkbox { display: flex; align-items: start; gap: .5rem; }
    .terms-workflow input:not([type=checkbox]), .terms-workflow select { width: 100%; min-height: 2.75rem; }
    .terms-workflow input[type=file] { min-height: auto; }
    .signed-pdf-evidence { overflow-wrap: anywhere; }
    textarea { width: 100%; min-width: 0; }
    code, a, p, li { overflow-wrap: anywhere; }
    summary { cursor: pointer; }
  `,
  template: `
    <section aria-labelledby="commercial-documents-heading">
      <h2 id="commercial-documents-heading">Commercial documents</h2>
      @if (loading()) {
        <mat-progress-bar mode="indeterminate" aria-label="Loading commercial documents" />
      }
      @if (error()) {
        <p role="alert">{{ error() }}</p>
      }
      @if (basisNeedsReview()) {
        <p role="status">Refresh and review the current quotation prerequisites before generating a document. Resolve any unconfirmed outcome first.</p>
      }
      <button matButton [disabled]="busy()" (click)="load()">Refresh document state</button>
      <button
        matButton
        [disabled]="busy() || uncertain() || !tabDraft.scope()"
        (click)="saveTabDraft()"
      >
        Save document tab draft
      </button>
      <button
        matButton
        [disabled]="busy() || uncertain() || !tabDraft.scope()"
        (click)="recoverTabDraft()"
      >
        Recover document tab draft
      </button>
      @if (data(); as w) {
        <details>
          <summary>Generation basis and retained artifacts</summary>
          <p>Reviewed quotation <code>{{ w.quotationId ?? 'Not configured' }}</code>.
            Firm profile {{ w.profileVersion ?? 'Not configured' }} · {{ w.firmName }}</p>
          <p>Each artifact keeps its original quotation, firm profile and template identity. Revise and
            approve a new quotation to reissue. Visual signatures and seals do not establish electronic-signature provider acceptance.</p>
        </details>
        <label
          ><input type="checkbox" [(ngModel)]="reviewed" [disabled]="busy() || basisNeedsReview()" />I reviewed this
          quotation, firm profile and document action.</label
        >
        @if (w.commonBlockers.length) {
          <section aria-label="Prerequisites for all three documents">
            <h3>Prerequisites for all three documents</h3>
            <ul>@for (blocker of w.commonBlockers; track blocker) { <li>{{ blocker }}</li> }</ul>
          </section>
        }
        <div class="document-grid">
        <article><h3>Brief quotation</h3>
        <p>{{ basisNeedsReview() ? 'Refresh required' : quotationBlockers(w).length ? 'Blocked' : 'Review generation basis' }}</p>
        <ul>
          @for (b of w.quotationBlockers ?? []; track b) {
            <li>{{ b }}</li>
          }
        </ul>
        <button
          matButton
          [disabled]="busy() || uncertain() || basisNeedsReview() || !reviewed || quotationBlockers(w).length > 0"
          (click)="generate('quotation', $event.currentTarget)"
        >
          Generate brief quotation
        </button>
        </article>
        <article><h3>Engagement letter</h3>
        <p>{{ basisNeedsReview() ? 'Refresh required' : w.letterBlockers.length ? 'Blocked' : 'Review generation basis' }}</p>
        <ul>
          @for (b of documentOnlyBlockers(w.letterBlockers, w.commonBlockers); track b) {
            <li>{{ b }}</li>
          }
        </ul>
        <button
          matButton
          [disabled]="busy() || uncertain() || basisNeedsReview() || !reviewed || w.letterBlockers.length > 0"
          (click)="generate('letter', $event.currentTarget)"
        >
          Generate engagement letter
        </button>
        <section class="terms-workflow" aria-label="Engagement letter terms workflow">
          <h4>Engagement letter terms</h4>
          <p role="status">State: {{ w.terms.status | codeLabel }}</p>
          @if (w.terms.blocker) { <p>{{ w.terms.blocker }}</p> }
          @if (w.terms.documentId && w.terms.documentSha256) {
            <p>Exact letter <code>{{ w.terms.documentId }}</code> · SHA-256 <code>{{ w.terms.documentSha256 }}</code></p>
          }
          @if (w.terms.status === 'GENERATED' && w.terms.documentId && w.terms.canRecordAuthorization) {
            <label class="checkbox"><input type="checkbox" [(ngModel)]="termsReviewed" [disabled]="busy() || uncertain()" />
              I reviewed this exact engagement letter and authorize it for issue.</label>
            <button matButton [disabled]="busy() || uncertain() || !termsReviewed" (click)="recordTerms('authorization', $event.currentTarget)">
              Authorize letter issue
            </button>
          }
          @if (w.terms.status === 'PARTNER_AUTHORIZED' && w.terms.documentId && w.terms.canRecordDispatch) {
            <p>Designated signatory: {{ w.terms.recipientName }} · {{ w.terms.recipientEmail }}
              · authority recorded as {{ w.terms.recipientAuthorityBasis }}</p>
            <label>Dispatch channel
              <select [(ngModel)]="termsDispatchChannel" (ngModelChange)="termsReviewed = false" [disabled]="busy() || uncertain()">
                <option value="EMAIL">Email</option><option value="SIGNED_LETTER">Signed letter</option>
                <option value="IN_PERSON">In person</option><option value="PHONE">Phone</option>
              </select>
            </label>
            <label>Dispatch source evidence reference
              <input [(ngModel)]="termsDispatchEvidenceReference" (ngModelChange)="termsReviewed = false" maxlength="1000" required [disabled]="busy() || uncertain()" />
            </label>
            <label class="checkbox"><input type="checkbox" [(ngModel)]="termsReviewed" [disabled]="busy() || uncertain()" />
              I completed dispatch of this exact letter through the selected channel and retained the referenced source evidence.</label>
            <button matButton [disabled]="busy() || uncertain() || !termsReviewed || !termsDispatchEvidenceReference.trim()" (click)="recordTerms('dispatch', $event.currentTarget)">
              Record completed dispatch
            </button>
          }
          @if (w.terms.status === 'DISPATCHED' && w.terms.documentId && w.terms.dispatchRecordId && w.terms.canRecordAcceptance) {
            <p>Dispatched to {{ w.terms.recipientName }} · {{ w.terms.recipientEmail }}
              on {{ w.terms.dispatchedAt | utcTime }} through {{ w.terms.dispatchChannel | codeLabel }}.
              Dispatch source evidence: {{ w.terms.dispatchEvidenceReference }}. Record the client's response only after reviewing its source evidence.</p>
            <label>Response channel
              <select [(ngModel)]="termsChannel" (ngModelChange)="termsReviewed = false" [disabled]="busy() || uncertain()">
                <option value="EMAIL">Email</option><option value="SIGNED_LETTER">Signed letter</option>
                <option value="IN_PERSON">In person</option><option value="PHONE">Phone</option>
              </select>
            </label>
            <label>Response evidence reference
              <input [(ngModel)]="termsEvidenceReference" (ngModelChange)="termsReviewed = false" maxlength="1000" required [disabled]="busy() || uncertain()" />
            </label>
            <label>Client response time
              <input type="datetime-local" [(ngModel)]="termsAcceptedAt" (ngModelChange)="termsReviewed = false" required [disabled]="busy() || uncertain()" />
            </label>
            <label class="checkbox"><input type="checkbox" [(ngModel)]="termsReviewed" [disabled]="busy() || uncertain()" />
              I verified from the source evidence that this designated signatory accepted these exact letter terms.</label>
            <button matButton [disabled]="busy() || uncertain() || !termsReviewed || !termsEvidenceReference.trim() || !validTermsAcceptedAt()"
              (click)="recordTerms('acceptance', $event.currentTarget)">
              Record client terms acceptance
            </button>
          }
          @if (w.terms.status === 'SIGNED_PDF_PENDING' && w.terms.documentId && w.terms.acceptanceEvidenceId) {
            <p role="status">The designated signatory's response was recorded on {{ w.terms.acceptedAt | utcTime }}.
              Engagement work remains blocked until the exact management-signed PDF is retained and verified by a Partner.</p>
            @if (w.terms.canUploadSignedPdf) {
              <label>Management-signed Engagement Letter PDF
                <input type="file" accept="application/pdf,.pdf" (change)="selectSignedPdf($event)" [disabled]="busy() || uncertain()" />
              </label>
              @if (selectedSignedPdf) { <p>Selected {{ selectedSignedPdf.name }} · {{ selectedSignedPdf.size }} bytes</p> }
              <button matButton [disabled]="busy() || uncertain() || !selectedSignedPdf"
                (click)="uploadSignedPdf(w.proposalId, w.terms, $event.currentTarget)">
                Retain signed PDF evidence
              </button>
            }
            @if (w.terms.signedPdfEvidence?.length) {
              <h5>Retained PDF candidates</h5>
              <ul class="signed-pdf-evidence">
                @for (candidate of w.terms.signedPdfEvidence; track candidate.id) {
                  <li>
                    <a [href]="signedPdfDownloadUrl(w.proposalId, w.terms, candidate)" [download]="candidate.fileName">{{ candidate.fileName }}</a>
                    · SHA-256 <code>{{ candidate.sha256 }}</code> · uploaded {{ candidate.uploadedAt | utcTime }}
                    @if (candidate.verifiedAt) {
                      <p>Verified by Partner <code>{{ candidate.verifiedByUserId }}</code> · {{ candidate.verifiedAt | utcTime }}.
                        {{ candidate.verificationReason }}</p>
                    }
                  </li>
                }
              </ul>
            }
            @if (w.terms.canVerifySignedPdf && unverifiedSignedPdfs(w.terms).length) {
              <label>PDF reviewed
                <select [(ngModel)]="selectedSignedPdfEvidenceId" (ngModelChange)="signedPdfVerificationReviewed = false"
                  [disabled]="busy() || uncertain()">
                  <option value="">Select the exact uploaded PDF</option>
                  @for (candidate of unverifiedSignedPdfs(w.terms); track candidate.id) {
                    <option [value]="candidate.id">{{ candidate.fileName }} · {{ candidate.sha256 }}</option>
                  }
                </select>
              </label>
              <label>Partner verification record
                <textarea [(ngModel)]="signedPdfVerificationReason" (ngModelChange)="signedPdfVerificationReviewed = false"
                  maxlength="2000" [disabled]="busy() || uncertain()"></textarea>
              </label>
              <label class="checkbox"><input type="checkbox" [(ngModel)]="signedPdfVerificationReviewed" [disabled]="busy() || uncertain()" />
                I reviewed the exact uploaded PDF, management signatory and completeness of the signed letter.</label>
              <button matButton [disabled]="busy() || uncertain() || !signedPdfVerificationReviewed ||
                  !selectedSignedPdfEvidenceId || signedPdfVerificationReason.trim().length < 10"
                (click)="verifySignedPdf(w.proposalId, w.terms, $event.currentTarget)">
                Record Partner PDF verification
              </button>
            }
          }
          @if (w.terms.status === 'ACCEPTED') {
            <p role="status">Accepted by {{ w.terms.recipientName }} on {{ w.terms.acceptedAt | utcTime }} through
              {{ w.terms.channel | codeLabel }}. Evidence: {{ w.terms.evidenceReference }}</p>
            @if (w.terms.channel === 'SIGNED_LETTER') {
              @for (candidate of verifiedSignedPdfs(w.terms); track candidate.id) {
                <p>Partner verified the management-signed PDF on {{ candidate.verifiedAt | utcTime }}.
                  <a [href]="signedPdfDownloadUrl(w.proposalId, w.terms, candidate)" [download]="candidate.fileName">Download the exact retained PDF</a>
                  · SHA-256 <code>{{ candidate.sha256 }}</code> · {{ candidate.verificationReason }}</p>
              }
            }
            <p>Recorded evidence does not establish electronic-signature provider acceptance or legal validity.</p>
          }
          @if (w.terms.authorizationEvidenceId) {
            <p>Partner authorization <code>{{ w.terms.authorizationEvidenceId }}</code> · {{ w.terms.authorizedAt | utcTime }}</p>
          }
          @if (w.terms.dispatchRecordId) {
            <p>Dispatch evidence <code>{{ w.terms.dispatchRecordId }}</code></p>
          }
          @if (w.terms.acceptanceEvidenceId) {
            <p>Terms acceptance evidence <code>{{ w.terms.acceptanceEvidenceId }}</code></p>
          }
        </section>
        </article>
        <article class="document-tender"><h3>Comprehensive five-chapter proposal</h3>
        <p>{{ basisNeedsReview() ? 'Refresh required' : w.tenderBlockers.length ? 'Blocked' : 'Review preparation' }}</p>
        <details>
          <summary>Firm profile chapters</summary>
          <h4>History and registrations</h4>
          <p>{{ w.history }}</p>
          <h4>Industry credentials</h4>
          <p>{{ w.credentials }}</p>
          <h4>Methodology</h4>
          <p>{{ w.methodology }}</p>
        </details>
        <ul>
          @for (b of documentOnlyBlockers(w.tenderBlockers, w.commonBlockers); track b) {
            <li>{{ b }}</li>
          }
        </ul>
        <details [open]="tenderOpen()" (toggle)="tenderOpen.set($any($event.target).open)">
        <summary>Prepare comprehensive proposal</summary>
        <label
          >Assigned Partner and team CVs<textarea
            [(ngModel)]="teamCvs"
            (ngModelChange)="reviewed = false"
            maxlength="16000"
            [disabled]="busy()"
          ></textarea>
        </label>
        <label
          >Deliverables timeline<textarea
            [(ngModel)]="timeline"
            (ngModelChange)="reviewed = false"
            maxlength="8000"
            [disabled]="busy()"
          ></textarea>
        </label>
        <button
          matButton
          [disabled]="
            busy() ||
            uncertain() ||
            basisNeedsReview() ||
            !reviewed ||
            !teamCvs.trim() ||
            !timeline.trim() ||
            w.tenderBlockers.length > 0
          "
          (click)="generate('tender', $event.currentTarget)"
        >
          Generate comprehensive proposal
        </button>
        </details>
        </article>
        </div>
        <h3>Generated documents</h3>
        <ul>
          @for (d of w.documents; track d.id) {
            <li>
              <a [href]="'/api/commercial/documents/' + d.id + '/download'" download>{{
                d.fileName
              }}</a>
              <p>
                {{ d.kind | codeLabel }} · template {{ d.templateVersion }} · profile {{ d.profileVersion }} ·
                {{ d.createdAt | utcTime }}
              </p>
              <details><summary>Immutable identity</summary>
                Document <code>{{ d.id }}</code> · quotation <code>{{ d.quotationId }}</code> ·
                SHA-256 <code>{{ d.sha256 }}</code> · created <time [attr.datetime]="d.createdAt">{{ d.createdAt }}</time>
              </details>
            </li>
          } @empty {
            <li>No generated artifacts yet.</li>
          }
        </ul>
        @if (uncertain()) {
          <p>Compare the persisted artifacts before another command.</p>
          <button matButton [disabled]="busy()" (click)="acknowledge()">
            I reviewed the persisted document outcome
          </button>
        }
      }
      <p #documentOutcome tabindex="-1" role="status">{{ message() }}</p>
    </section>
  `,
})
export class CommercialDocuments {
  readonly proposalId = input.required<string>();
  readonly basisNeedsReview = input(false);
  readonly changed = output<'quotation' | 'letter' | 'tender' | 'reconciled'>();
  private readonly http = inject(HttpClient);
  private readonly session = inject(SessionService);
  private readonly hostElement = inject(ElementRef<HTMLElement>);
  private readonly renderInjector = inject(Injector);
  private read?: Subscription;
  private write?: Subscription;
  private fence = 0;
  private focusInteraction = 0;
  private readonly documentOutcome = viewChild<ElementRef<HTMLElement>>('documentOutcome');
  readonly data = signal<Workspace | null>(null);
  readonly loading = signal(false);
  readonly error = signal('');
  readonly busy = signal(false);
  readonly uncertain = signal(false);
  readonly message = signal('');
  readonly tenderOpen = signal(false);
  readonly tabDraft = new CommercialFormDraft(
    () => ({ teamCvs: this.teamCvs, timeline: this.timeline }),
    (v) => textFields(v, { teamCvs: 16000, timeline: 8000 }),
  );
  saveTabDraft(): boolean {
    if (!this.data() || this.busy() || this.uncertain()) return false;
    const saved = this.tabDraft.save();
    this.message.set(
      saved
        ? 'Unsubmitted document fields saved in this tab without review confirmation.'
        : 'Tab draft could not be saved.',
    );
    return saved;
  }
  recoverTabDraft(): void {
    if (!this.data() || this.busy() || this.uncertain()) return;
    const fields = this.tabDraft.recover();
    if (fields) {
      this.teamCvs = fields.teamCvs;
      this.timeline = fields.timeline;
      this.tenderOpen.set(true);
      this.reviewed = false;
      this.message.set('Document fields recovered. Review current blockers and inputs again.');
    } else this.message.set('No compatible document tab draft is available.');
  }
  reviewed = false;
  termsReviewed = false;
  termsDispatchChannel: NonNullable<LetterTerms['dispatchChannel']> = 'EMAIL';
  termsDispatchEvidenceReference = '';
  termsChannel: LetterTerms['channel'] = 'EMAIL';
  termsEvidenceReference = '';
  termsAcceptedAt = localDateTimeNow();
  selectedSignedPdf: File | null = null;
  selectedSignedPdfEvidenceId = '';
  signedPdfVerificationReason = '';
  signedPdfVerificationReviewed = false;
  teamCvs = '';
  timeline = '';
  constructor() {
    effect(() => {
      this.proposalId();
      this.session.invalidation();
      const staff = this.session.current()?.staff;
      untracked(() => {
        this.fence++;
        this.tabDraft.reset();
        this.read?.unsubscribe();
        this.write?.unsubscribe();
        this.data.set(null);
        this.busy.set(false);
        this.uncertain.set(false);
        this.message.set('');
        this.reviewed = false;
        this.termsReviewed = false;
        this.termsDispatchChannel = 'EMAIL';
        this.termsDispatchEvidenceReference = '';
        this.termsEvidenceReference = '';
        this.termsAcceptedAt = localDateTimeNow();
        this.selectedSignedPdf = null;
        this.selectedSignedPdfEvidenceId = '';
        this.signedPdfVerificationReason = '';
        this.signedPdfVerificationReviewed = false;
        this.teamCvs = this.timeline = '';
        this.tenderOpen.set(false);
        if (staff) this.load();
      });
    });
    inject(DestroyRef).onDestroy(() => {
      this.fence++;
      this.read?.unsubscribe();
      this.write?.unsubscribe();
    });
  }
  acknowledge(): void {
    if (this.data() && !this.busy()) {
      this.uncertain.set(false);
      this.changed.emit('reconciled');
      this.reviewed = false;
      this.termsReviewed = false;
      this.message.set(
        'Persisted outcome reviewed. Review the current inputs before another command.',
      );
    }
  }
  recordFocusInteraction(): void {
    this.focusInteraction++;
  }
  private documentFocusOwner(): string {
    const session = this.session.current();
    return `${this.fence}:${this.proposalId()}:${this.session.invalidation()}:${session?.firmId ?? ''}:${session?.userId ?? ''}:${session?.generation ?? ''}:${session?.staff ?? false}`;
  }
  private documentFocusOrigin(trigger?: EventTarget | null): DocumentFocusOrigin | null {
    const host = this.hostElement.nativeElement;
    const document = host.ownerDocument;
    if (
      !(trigger instanceof HTMLButtonElement) ||
      !host.contains(trigger) ||
      (document.activeElement !== trigger && document.activeElement !== document.body)
    )
      return null;
    return {
      element: trigger,
      interaction: this.focusInteraction,
      owner: this.documentFocusOwner(),
    };
  }
  private focusDocumentOutcome(origin: DocumentFocusOrigin): void {
    afterNextRender(
      () => {
        const document = this.hostElement.nativeElement.ownerDocument;
        if (
          origin.owner !== this.documentFocusOwner() ||
          origin.interaction !== this.focusInteraction ||
          (document.activeElement !== origin.element && document.activeElement !== document.body)
        )
          return;
        this.documentOutcome()?.nativeElement.focus();
      },
      { injector: this.renderInjector },
    );
  }
  documentOnlyBlockers(blockers: string[], common: string[]): string[] {
    return blockers.filter(blocker => !common.includes(blocker));
  }
  quotationBlockers(workspace: Workspace): string[] {
    return [...workspace.commonBlockers, ...(workspace.quotationBlockers ?? [])];
  }
  validTermsAcceptedAt(): boolean {
    return Number.isFinite(Date.parse(this.termsAcceptedAt));
  }
  selectSignedPdf(event: Event): void {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0] ?? null;
    if (file && (!file.name.toLowerCase().endsWith('.pdf') || file.size < 1 || file.size > 10 * 1024 * 1024)) {
      this.selectedSignedPdf = null;
      input.value = '';
      this.message.set('Choose a signed PDF of at most 10 MB. The server will verify that its bytes form a readable, unencrypted PDF.');
      return;
    }
    this.selectedSignedPdf = file;
    this.message.set(file ? 'Review the selected source file before retaining it.' : '');
  }
  signedPdfDownloadUrl(proposalId: string, terms: LetterTerms, candidate: SignedPdfCandidate): string {
    if (!terms.documentId || !terms.acceptanceEvidenceId) return '';
    return `/api/ui/proposals/${proposalId}/documents/${terms.documentId}/acceptance/${terms.acceptanceEvidenceId}/signed-pdfs/${candidate.id}`;
  }
  unverifiedSignedPdfs(terms: LetterTerms): SignedPdfCandidate[] {
    return (terms.signedPdfEvidence ?? []).filter(candidate => candidate.verifiedAt === null);
  }
  verifiedSignedPdfs(terms: LetterTerms): SignedPdfCandidate[] {
    return (terms.signedPdfEvidence ?? []).filter(candidate => candidate.verifiedAt !== null);
  }
  uploadSignedPdf(proposalId: string, terms: LetterTerms, trigger?: EventTarget | null): void {
    const file = this.selectedSignedPdf;
    if (!terms.canUploadSignedPdf || terms.status !== 'SIGNED_PDF_PENDING' || !terms.documentId ||
        !terms.documentSha256 || !terms.acceptanceEvidenceId || !file || this.busy() || this.uncertain()) return;
    const body = new FormData();
    body.append('letterSha256', terms.documentSha256);
    body.append('file', file, file.name);
    const path = `/api/ui/proposals/${proposalId}/documents/${terms.documentId}/acceptance/${terms.acceptanceEvidenceId}/signed-pdf`;
    this.runSignedPdfCommand(this.http.post<unknown>(path, body), trigger,
      'Retained the exact signed PDF bytes and SHA-256.', 'Signed PDF upload outcome unconfirmed. Refresh and reconcile its exact digest.', true);
  }
  verifySignedPdf(proposalId: string, terms: LetterTerms, trigger?: EventTarget | null): void {
    const candidate = (terms.signedPdfEvidence ?? []).find(x => x.id === this.selectedSignedPdfEvidenceId && x.verifiedAt === null);
    if (!terms.canVerifySignedPdf || terms.status !== 'SIGNED_PDF_PENDING' || !terms.documentId ||
        !terms.documentSha256 || !terms.acceptanceEvidenceId || !candidate || !this.signedPdfVerificationReviewed ||
        this.signedPdfVerificationReason.trim().length < 10 || this.signedPdfVerificationReason.trim().length > 2000 ||
        this.busy() || this.uncertain()) return;
    const path = `/api/ui/proposals/${proposalId}/documents/${terms.documentId}/acceptance/${terms.acceptanceEvidenceId}/signed-pdfs/${candidate.id}/verification`;
    this.runSignedPdfCommand(this.http.post<unknown>(path, {
      letterSha256: terms.documentSha256, pdfSha256: candidate.sha256,
      reason: this.signedPdfVerificationReason.trim(), reviewed: true,
    }), trigger, 'Partner verification was recorded for the exact signed PDF.',
    'Partner verification outcome unconfirmed. Refresh and reconcile the retained PDF and verification record.');
  }
  private runSignedPdfCommand(request: Observable<unknown>, trigger: EventTarget | null | undefined,
    successMessage: string, unknownMessage: string, clearSelectedFile = false): void {
    const fence = this.fence;
    const focusOrigin = this.documentFocusOrigin(trigger);
    this.busy.set(true);
    this.message.set('Retaining signed Engagement Letter evidence…');
    this.write = request.pipe(timeout(30000)).subscribe({
      next: value => {
        if (fence !== this.fence) return;
        this.busy.set(false);
        const result = value as { id?: unknown };
        if (typeof result?.id !== 'string' || !guidPattern.test(result.id)) {
          this.uncertain.set(true); this.data.set(null); this.message.set(unknownMessage);
          if (focusOrigin) this.focusDocumentOutcome(focusOrigin);
          return;
        }
        this.signedPdfVerificationReviewed = false;
        this.signedPdfVerificationReason = '';
        this.selectedSignedPdfEvidenceId = '';
        if (clearSelectedFile) this.selectedSignedPdf = null;
        this.changed.emit('letter');
        this.message.set(successMessage);
        if (focusOrigin) this.focusDocumentOutcome(focusOrigin);
        this.load();
      },
      error: failure => {
        if (fence !== this.fence) return;
        this.busy.set(false);
        this.signedPdfVerificationReviewed = false;
        this.uncertain.set(!(failure.status >= 400 && failure.status < 500));
        this.data.set(null);
        this.message.set(this.uncertain() ? unknownMessage :
          'Signed PDF evidence command refused. Refresh the current engagement letter and exact evidence before retrying.');
        if (failure.status === 401) this.session.clear();
        else if (focusOrigin) this.focusDocumentOutcome(focusOrigin);
      },
    });
  }
  recordTerms(action: 'authorization' | 'dispatch' | 'acceptance', trigger?: EventTarget | null): void {
    const workspace = this.data();
    const terms = workspace?.terms;
    if (!workspace || !terms?.documentId || !terms.documentSha256 || !this.termsReviewed || this.busy() || this.uncertain()) return;
    if (action === 'authorization' && !terms.canRecordAuthorization) return;
    if (action === 'dispatch' && !terms.canRecordDispatch) return;
    if (action === 'dispatch' && (!this.termsDispatchEvidenceReference.trim() || this.termsDispatchEvidenceReference.trim().length > 1000)) return;
    if (action === 'acceptance' && (!terms.canRecordAcceptance || !terms.dispatchRecordId ||
        !this.termsEvidenceReference.trim() || !this.validTermsAcceptedAt())) return;
    const path = `/api/ui/proposals/${workspace.proposalId}/documents/${terms.documentId}/${action}`;
    const payload = action === 'acceptance'
      ? { dispatchRecordId: terms.dispatchRecordId, letterSha256: terms.documentSha256, channel: this.termsChannel,
          evidenceReference: this.termsEvidenceReference.trim(), acceptedAt: new Date(this.termsAcceptedAt).toISOString(), reviewed: true }
      : action === 'dispatch'
        ? { letterSha256: terms.documentSha256, channel: this.termsDispatchChannel,
            evidenceReference: this.termsDispatchEvidenceReference.trim(), reviewed: true }
        : { letterSha256: terms.documentSha256, reviewed: true };
    const fence = this.fence;
    const focusOrigin = this.documentFocusOrigin(trigger);
    this.busy.set(true);
    this.message.set(action === 'authorization' ? 'Recording Partner letter authorization…' :
      action === 'dispatch' ? 'Recording completed letter dispatch…' : 'Recording client terms response evidence…');
    this.write = this.http.post<unknown>(path, payload).pipe(timeout(30000)).subscribe({
      next: value => {
        if (fence !== this.fence) return;
        this.busy.set(false);
        this.termsReviewed = false;
        const result = value as { id?: unknown };
        if (typeof result?.id !== 'string' || !guidPattern.test(result.id)) {
          this.uncertain.set(true); this.data.set(null);
          this.message.set('Outcome unconfirmed. Refresh and reconcile the exact engagement letter evidence.');
          if (focusOrigin) this.focusDocumentOutcome(focusOrigin);
          return;
        }
        this.message.set(action === 'authorization' ? 'Partner authorization recorded for the exact letter.' :
          action === 'dispatch' ? 'Completed dispatch recorded. No message was sent by this action.' :
          'Client terms acceptance evidence recorded for the exact letter.');
        this.changed.emit('letter');
        if (focusOrigin) this.focusDocumentOutcome(focusOrigin);
        this.load();
      },
      error: failure => {
        if (fence !== this.fence) return;
        this.busy.set(false); this.termsReviewed = false;
        this.uncertain.set(!(failure.status >= 400 && failure.status < 500));
        this.data.set(null);
        this.message.set(this.uncertain() ? 'Outcome unconfirmed. Refresh and reconcile the exact letter evidence before another command.' :
          'Terms workflow command refused. Refresh the current letter, Partner clearance, recipient route and evidence.');
        if (failure.status === 401) this.session.clear();
        else if (focusOrigin) this.focusDocumentOutcome(focusOrigin);
      },
    });
  }
  generate(kind: 'quotation' | 'letter' | 'tender', trigger?: EventTarget | null): void {
    const w = this.data();
    if (
      !w ||
      !w.quotationId ||
      !w.profileVersion ||
      !this.reviewed ||
      this.basisNeedsReview() ||
      (kind === 'quotation' && this.quotationBlockers(w).length > 0) ||
      this.busy() ||
      this.uncertain()
    )
      return;
    const fence = this.fence;
    const focusOrigin = this.documentFocusOrigin(trigger);
    this.busy.set(true);
    this.message.set('Generating reviewed document…');
    this.write = this.http
      .post<unknown>('/api/ui/proposals/' + this.proposalId() + '/documents/' + kind, {
        quotationId: w.quotationId,
        profileVersion: w.profileVersion,
        reviewed: this.reviewed,
        teamCvs: this.teamCvs,
        timeline: this.timeline,
      })
      .pipe(timeout(30000))
      .subscribe({
        next: (value) => {
          if (fence !== this.fence) return;
          this.busy.set(false);
          this.reviewed = false;
          const result = value as { id?: unknown };
          if (typeof result?.id !== 'string' || !guidPattern.test(result.id)) {
            this.uncertain.set(true);
            this.data.set(null);
            this.message.set('Outcome unconfirmed. Refresh persisted artifacts.');
            if (focusOrigin) this.focusDocumentOutcome(focusOrigin);
            return;
          }
          this.message.set(
            kind === 'tender'
              ? 'Immutable document available. Exact reviewed inputs reuse the retained artifact.'
              : 'Immutable document available. An existing document is reused for the same quotation.',
          );
          if (focusOrigin) this.focusDocumentOutcome(focusOrigin);
          this.changed.emit(kind);
          this.load();
        },
        error: (failure) => {
          if (fence !== this.fence) return;
          this.busy.set(false);
          this.reviewed = false;
          this.uncertain.set(!(failure.status >= 400 && failure.status < 500));
          this.data.set(null);
          this.message.set(
            this.uncertain()
              ? 'Outcome unconfirmed. Refresh and review persisted artifacts before another command.'
              : kind === 'tender' && failure.status === 400 && failure.error?.code === 'revision.stale'
                ? 'Generation refused. Review current quotation/profile and retained artifacts. Changed or unverifiable tender inputs require a newly approved quotation revision.'
                : 'Generation refused. Refresh and resolve current quotation, profile, acceptance, Partner authority or signature/seal prerequisites.',
          );
          if (failure.status === 401) this.session.clear();
          else if (focusOrigin) this.focusDocumentOutcome(focusOrigin);
        },
      });
  }
  load(): void {
    this.read?.unsubscribe();
    this.data.set(null);
    this.error.set('');
    this.reviewed = false;
    this.termsReviewed = false;
    if (!guidPattern.test(this.proposalId()) || !this.session.current()?.staff) return;
    const fence = this.fence;
    this.loading.set(true);
    this.read = this.http
      .get<unknown>('/api/ui/proposals/' + this.proposalId() + '/documents')
      .pipe(timeout(15000))
      .subscribe({
        next: (value) => {
          if (fence !== this.fence) return;
          try {
            const w = decodeDocuments(value);
            if (w.proposalId !== this.proposalId()) throw new Error('Wrong proposal');
            this.data.set(w);
            void this.tabDraft.bind(`commercial-documents:${w.proposalId}`, w);
          } catch {
            this.error.set('Unsupported document response.');
          }
          this.loading.set(false);
        },
        error: (failure) => {
          if (fence !== this.fence) return;
          this.loading.set(false);
          this.error.set(
            'Commercial documents unavailable. Current firm-wide commercial access is required.',
          );
          if (failure.status === 401) this.session.clear();
        },
      });
  }
}
