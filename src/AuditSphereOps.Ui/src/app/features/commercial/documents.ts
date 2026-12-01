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
import { Subscription, timeout } from 'rxjs';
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
    v['documents'].length > 100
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
  return v as unknown as Workspace;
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
