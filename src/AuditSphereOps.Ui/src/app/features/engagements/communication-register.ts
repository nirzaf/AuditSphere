import { Component, computed, effect, inject, input, linkedSignal, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { Api } from '../../core/api';
import { guidPattern } from '../../core/contracts';
import { arr, bool, date, decode, guid, instant, nat, nullable, obj, oneOf, str } from '../../core/decode';
import { SessionService } from '../../core/session';
import { DraftScope, PendingRequestReference, TabDrafts, pendingRequestReference } from '../../core/tab-drafts';
import { CommandMessage, StateBlock, UtcTimePipe } from '../../core/ui';
import { progressResource } from '../practice/engagement-progress';

const kinds = ['MEETING', 'PHONE_CALL', 'CORRESPONDENCE'] as const;
const pageShape = obj({
  engagementId: guid, canRecord: bool, page: nat, hasMore: bool,
  entries: arr(obj({
    id: guid, kind: oneOf(...kinds), occurredOn: date, subject: str(200), notes: str(6000),
    correspondenceReference: nullable(str(250)), commitment: nullable(str(2000)), followUpOn: nullable(date),
    responsibleName: nullable(str(200)), recordedByName: nullable(str(200)), recordedAtUtc: instant,
  }), 20),
  eligibleStaff: arr(obj({ userId: guid, name: str(200) }), 100),
});
const receiptShape = obj({ engagementId: guid, requestId: guid, noteId: guid });
const emptyDraft = () => ({
  kind: 'MEETING', occurredOn: new Date().toISOString().slice(0, 10), subject: '', notes: '',
  correspondenceReference: '', commitment: '', followUpOn: '', responsibleUserId: '',
});
const labels = { MEETING: 'Meeting', PHONE_CALL: 'Telephone conversation', CORRESPONDENCE: 'Correspondence' } as const;

async function digest(value: unknown): Promise<string> {
  const bytes = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(JSON.stringify(value)));
  return Array.from(new Uint8Array(bytes), byte => byte.toString(16).padStart(2, '0')).join('');
}

@Component({
  selector: 'audit-communication-register',
  imports: [FormsModule, MatButtonModule, StateBlock, CommandMessage, UtcTimePipe],
  templateUrl: './communication-register.html',
  styles: [`
    :host { display: block; min-inline-size: 0; }
    form, article { margin-block: 1rem; }
    fieldset { min-inline-size: 0; }
    .register-fields { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 14rem), 1fr)); gap: 1rem; }
    .register-fields label { display: grid; gap: .25rem; min-inline-size: 0; }
    .register-fields input, .register-fields select, .register-fields textarea { min-inline-size: 0; inline-size: 100%; box-sizing: border-box; }
    .wide { grid-column: 1 / -1; }
    .register-notes { white-space: pre-wrap; overflow-wrap: anywhere; }
    article { border-block-end: 1px solid var(--as-line); padding-block-end: .75rem; overflow-wrap: anywhere; }
    nav { display: flex; flex-wrap: wrap; gap: .5rem; align-items: center; }
  `],
})
export class CommunicationRegister {
  private readonly session = inject(SessionService);
  private readonly api = inject(Api);
  private readonly drafts = inject(TabDrafts);
  readonly engagementId = input.required<string>();
  readonly busy = signal(false);
  readonly message = signal('');
  readonly failed = signal(false);
  readonly pending = signal<PendingRequestReference | null>(null);
  readonly recoveryBlocked = signal(false);
  readonly labels = labels;
  draft = emptyDraft();

  private readonly owner = computed(() => {
    const actor = this.session.current(), id = this.engagementId();
    return actor?.staff && guidPattern.test(id)
      ? JSON.stringify([actor.firmId, actor.userId, actor.generation, this.session.invalidation(), id]) : null;
  });
  readonly page = linkedSignal({ source: this.owner, computation: () => 0 });
  private readonly url = computed(() => this.owner() ? '/api/ui/engagements/' + this.engagementId() + '/communication-register' : null);
  readonly view = progressResource(() => this.url() ? this.url() + '?page=' + this.page() : null, value => {
    const decoded = decode(pageShape, value);
    if (decoded.engagementId !== this.engagementId() || decoded.page !== this.page() ||
        new Set(decoded.entries.map(entry => entry.id)).size !== decoded.entries.length ||
        new Set(decoded.eligibleStaff.map(staff => staff.userId)).size !== decoded.eligibleStaff.length ||
        (decoded.hasMore && decoded.entries.length !== 20) || (!decoded.canRecord && decoded.eligibleStaff.length))
      throw new Error('Wrong communication register context.');
    return decoded;
  }, 'The communication register is unavailable in your current engagement scope.', { poll: false });

  constructor() {
    effect(() => {
      this.owner();
      untracked(() => {
        this.draft = emptyDraft(); this.pending.set(null);
        this.busy.set(false); this.message.set(''); this.failed.set(false); this.recoveryBlocked.set(false);
      });
    });
    effect(() => {
      const owner = this.owner();
      if (!owner || !this.view.data()) return;
      void this.restoreReference(owner);
    });
  }

  private async scope(): Promise<DraftScope> {
    const id = this.engagementId();
    return { entity: 'engagement-communication-request/' + id, baseRevision: await digest(['communication-register', id]) };
  }

  private async restoreReference(owner: string): Promise<void> {
    try {
      const scope = await this.scope();
      if (this.owner() !== owner || !this.view.data() || this.busy()) return;
      const retained = this.drafts.readPendingRequest(scope);
      this.pending.set(retained.state === 'ready' ? retained.draft.value : null);
      this.recoveryBlocked.set(retained.state === 'stale' || retained.state === 'unavailable');
    } catch {
      if (this.owner() === owner) this.recoveryBlocked.set(true);
    }
  }

  async save(): Promise<void> {
    const owner = this.owner(), url = this.url(), current = this.view.data();
    if (!owner || !url || !current?.canRecord || this.busy() || this.recoveryBlocked()) return;
    const draft = this.draft;
    const fields = {
      kind: draft.kind, occurredOn: draft.occurredOn, subject: draft.subject.trim(), notes: draft.notes.trim(),
      correspondenceReference: draft.correspondenceReference.trim() || null, commitment: draft.commitment.trim() || null,
      followUpOn: draft.followUpOn || null, responsibleUserId: draft.responsibleUserId || null,
    };
    this.busy.set(true); this.message.set(''); this.failed.set(false);
    try {
      const scope = await this.scope();
      if (this.owner() !== owner || !this.view.data()?.canRecord) return;
      const retained = this.drafts.readPendingRequest(scope);
      if (retained.state === 'stale' || retained.state === 'unavailable') {
        this.recoveryBlocked.set(true);
        return;
      }
      const reference = retained.state === 'ready' ? retained.draft.value : null;
      const requestId = reference?.requestId ?? crypto.randomUUID();
      const requestHash = await digest([requestId, fields]);
      if (this.owner() !== owner || !this.view.data()?.canRecord) return;
      if (reference && reference.requestHash !== requestHash) {
        this.report('Enter the original note and follow-up details to retry this request, or check its receipt.', true);
        return;
      }
      const sending = { requestId, requestHash };
      if (!reference && !this.drafts.save(scope, sending, pendingRequestReference, true)) {
        this.report('The request reference could not be saved in this tab. The note was not submitted.', true);
        return;
      }
      this.pending.set(sending);
      const result = await this.api.command<unknown>(url, { requestId, ...fields });
      if (this.owner() !== owner) return;
      if (!result.ok) {
        if (!reference && !result.unknown && ['communication.invalid', 'communication.staff-unavailable'].includes(result.code))
          this.clearReference(scope, sending);
        if (!result.unknown && (result.status === 401 || result.status === 403)) this.view.reload();
        this.report(this.pending() ? 'The note outcome is unconfirmed. Check its receipt before entering another note.' : result.message, true);
        return;
      }
      this.confirm(scope, sending, decode(receiptShape, result.value));
    } catch {
      if (this.owner() === owner) this.report('The note could not be confirmed. Check for a retained receipt before resubmitting.', true);
    } finally {
      if (this.owner() === owner) this.busy.set(false);
    }
  }

  async recover(): Promise<void> {
    const owner = this.owner(), url = this.url(), sending = this.pending();
    if (!owner || !url || !sending || !this.view.data() || this.busy()) return;
    this.busy.set(true); this.failed.set(false); this.message.set('');
    try {
      const scope = await this.scope();
      if (this.owner() !== owner) return;
      const result = await this.api.get(url + '/receipts/' + sending.requestId, receiptShape);
      if (this.owner() === owner) this.confirm(scope, sending, result);
    } catch {
      if (this.owner() === owner) this.report('A matching receipt could not be verified. Keep this request reference.', true);
    } finally {
      if (this.owner() === owner) this.busy.set(false);
    }
  }

  private confirm(scope: DraftScope, sending: PendingRequestReference, result: ReturnType<typeof receiptShape>): void {
    if (result.requestId !== sending.requestId || result.engagementId !== this.engagementId() || !this.clearReference(scope, sending)) {
      this.report('The confirmation could not be matched to the retained request. Keep its reference.', true);
      return;
    }
    this.draft = emptyDraft();
    this.report('Communication recorded.');
    if (this.page() === 0) this.view.reload();
    else this.page.set(0);
  }

  private clearReference(scope: DraftScope, sending: PendingRequestReference): boolean {
    const retained = this.drafts.readPendingRequest(scope);
    if (retained.state !== 'ready' || retained.draft.value.requestId !== sending.requestId ||
        retained.draft.value.requestHash !== sending.requestHash || !this.drafts.clear(scope.entity)) return false;
    this.pending.set(null);
    return true;
  }

  private report(message: string, failed = false): void {
    this.message.set(message); this.failed.set(failed);
  }
}
