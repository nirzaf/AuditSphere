import { Component, computed, DestroyRef, inject, input, linkedSignal, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api, CommandState } from '../../core/api';
import { arr, bool, date, dec, DecodeRefusal, guid, int, nat, nullable, obj, oneOf, requireReadOnlyReason, text, decimalInput } from '../../core/decode';
import { SessionService } from '../../core/session';
import { SHARED } from '../../core/ui';

export const decodeConsolidationGroupMembership = requireReadOnlyReason(obj({
  groupId: guid, groupCode: text, groupName: text, groupRevision: int,
  page: nat, pageSize: nat, total: nat,
  members: arr(obj({ id: guid, clientId: guid, clientName: text, effectiveFrom: date, effectiveTo: nullable(date),
    controlMethod: text, ownershipPercent: dec, economicInterestPercent: dec, evidenceReference: text, status: text, revision: int }), 100),
  eligibleClients: arr(obj({ id: guid, legalName: text }), 10000),
  canAddMember: bool,
  accessMode: nullable(oneOf('READ_ONLY', 'OPERATIONAL')),
  accessReason: nullable(text),
}));

type MembershipWorkspace = ReturnType<typeof decodeConsolidationGroupMembership>;
type MembershipRow = MembershipWorkspace['members'][number];
type MembershipIntent = {
  clientId: string; effectiveFrom: string; effectiveTo: string | null; controlMethod: string;
  ownershipPercent: string; economicInterestPercent: string; evidenceReference: string;
};
type PendingMembership = { groupId: string; intent: MembershipIntent };

function membershipUrl(groupId: string): string {
  return `/api/ui/consolidation/groups/${groupId}/members`;
}

/** Validates percentage points without converting through binary floating point. */
export function percentagePoints(value: string): string | null {
  const exact = decimalInput(value, 6);
  if (exact === null || exact.startsWith('-')) return null;
  const [wholeRaw, fraction = ''] = exact.split('.');
  const whole = wholeRaw.replace(/^0+(?=\d)/, '');
  if (whole.length > 3 || whole.length === 3 && (whole > '100' || whole === '100' && /[1-9]/.test(fraction))) return null;
  return exact;
}

function canonicalDecimal(value: string): string {
  const [wholeRaw, fractionRaw = ''] = value.split('.');
  const whole = wholeRaw.replace(/^0+(?=\d)/, '');
  const fraction = fractionRaw.replace(/0+$/, '');
  return fraction ? `${whole}.${fraction}` : whole;
}

function isDate(value: string): boolean {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(value)) return false;
  const date = new Date(`${value}T00:00:00.000Z`);
  return !Number.isNaN(date.valueOf()) && date.toISOString().slice(0, 10) === value;
}

function sameIntent(row: MembershipRow, intent: MembershipIntent): boolean {
  return row.clientId === intent.clientId && row.effectiveFrom === intent.effectiveFrom &&
    row.effectiveTo === intent.effectiveTo && row.controlMethod === intent.controlMethod.toUpperCase() &&
    canonicalDecimal(row.ownershipPercent) === canonicalDecimal(intent.ownershipPercent) &&
    canonicalDecimal(row.economicInterestPercent) === canonicalDecimal(intent.economicInterestPercent) &&
    row.evidenceReference === intent.evidenceReference;
}

@Component({
  selector: 'audit-consolidation-group-membership',
  imports: [FormsModule, ...SHARED],
  template: `
    <section class="panel" id="group-membership-panel" aria-labelledby="membership-heading">
      <h2 #membershipHeading id="membership-heading" tabindex="-1">Legal-entity perimeter</h2>
      <audit-state [loading]="history.loading()" [error]="history.error()" label="the authorized group membership history" />
      @let request = submission();
      @let cmd = request.command;
      @if (workspace(); as w) {
        @if (w.accessMode === 'READ_ONLY') { <p role="status" class="hint">Read-only — {{ w.accessReason }} Membership changes require explicit group authority.</p> }
        <p><strong>{{ w.groupName }} <code>{{ w.groupCode }}</code></strong></p>
        <p role="status">Group revision {{ w.groupRevision }} · {{ w.total }} membership records. Effective dates and approvals remain visible as history.</p>
        <p><small>Adding a membership increments the group revision. Scope versions pin the revision they were created against; stale scopes refuse perimeter-dependent preparation, calculation and approval until a current version is created.</small></p>
        <div class="table-scroll"><table aria-label="Effective-dated accounting group membership">
          <thead><tr><th>Legal entity</th><th>Effective period</th><th>Control method</th><th>Ownership</th><th>Economic interest</th><th>Evidence reference</th><th>Decision</th></tr></thead>
          <tbody>@for (m of w.members; track m.id) {
            <tr><td>{{ m.clientName }}<small><code>{{ m.clientId }}</code></small></td>
              <td>{{ m.effectiveFrom }} – {{ m.effectiveTo ?? 'Open-ended' }}<small>{{ periodState(m) }}</small></td>
              <td><code>{{ m.controlMethod }}</code></td><td>{{ m.ownershipPercent }}%</td><td>{{ m.economicInterestPercent }}%</td>
              <td>{{ m.evidenceReference }}</td><td><audit-status [value]="m.status" /></td></tr>
          } @empty { <tr><td colspan="7">No membership history is recorded for this group.</td></tr> }</tbody>
        </table></div>
        <nav class="actions" aria-label="Group membership history pages">
          <button type="button" (click)="membershipHeading.focus(); changePage(page() - 1)" [disabled]="page() === 0">Previous memberships</button>
          <span>Page {{ page() + 1 }} of {{ pageCount(w) }}</span>
          <button type="button" (click)="membershipHeading.focus(); changePage(page() + 1)" [disabled]="page() + 1 >= pageCount(w)">Next memberships</button>
        </nav>
        @if (w.canAddMember) {
          @let fields = draft();
          <form class="membership-form" (ngSubmit)="addMember()" aria-labelledby="add-membership-heading">
            <h3 id="add-membership-heading">Add effective-dated member</h3>
            <p><small>Only same-firm legal entities are available. Percentages use percentage points (for example, 75.5 means 75.5%), preserve up to six decimal places, and must be between 0 and 100. An overlapping period is refused by the server.</small></p>
            <label>Find a legal entity
              <input name="clientSearch" [ngModel]="clientSearch()" (ngModelChange)="clientSearch.set($event)" autocomplete="off" />
            </label>
            <label>Legal entity *
              <select name="clientId" [(ngModel)]="fields.clientId" required>
                <option value="">Choose a same-firm legal entity</option>
                @for (client of filteredClients(); track client.id) { <option [value]="client.id">{{ client.legalName }}</option> }
              </select>
            </label>
            <label>Effective from * <input name="effectiveFrom" type="date" [(ngModel)]="fields.effectiveFrom" required /></label>
            <label>Effective to <input name="effectiveTo" type="date" [(ngModel)]="fields.effectiveTo" /></label>
            <label>Control method * <input name="controlMethod" [(ngModel)]="fields.controlMethod" maxlength="100" required /></label>
            <label>Ownership percentage points * <input name="ownershipPercent" inputmode="decimal" [(ngModel)]="fields.ownershipPercent" required /></label>
            <label>Economic-interest percentage points * <input name="economicInterestPercent" inputmode="decimal" [(ngModel)]="fields.economicInterestPercent" required /></label>
            <label>Evidence reference * <input name="evidenceReference" [(ngModel)]="fields.evidenceReference" maxlength="2000" required /></label>
            @if (validationMessage()) { <p role="alert">{{ validationMessage() }}</p> }
            <button type="submit" [disabled]="cmd.busy() || cmd.uncertain()">{{ cmd.busy() ? 'Adding membership…' : 'Add membership' }}</button>
          </form>
        } @else {
          <p>Membership changes require an explicit Manager, Partner, or Administrator grant on this accounting group.</p>
        }
      }
      @if (cmd.uncertain()) {
        <section class="recovery" aria-labelledby="membership-recovery-heading">
          <h3 id="membership-recovery-heading">Membership outcome needs review</h3>
          <p role="alert">{{ cmd.message() }} AuditSphere will not resend this membership automatically.</p>
          @if (request.pending()?.groupId !== groupId()) { <p>Recovery checks the group where the membership was submitted.</p> }
          <button type="button" (click)="recoverMembership()" [disabled]="request.checking()">{{ request.checking() ? 'Checking saved membership…' : 'Check exact saved membership' }}</button>
          @if (request.error()) { <p role="alert">{{ request.error() }}</p> }
        </section>
      }
      @if (!cmd.uncertain() && (!request.messageGroupId() || request.messageGroupId() === groupId())) {
        <audit-command-message [message]="cmd.message()" [failed]="cmd.failed()" />
      }
    </section>
  `,
  styles: [`
    :host { display: block; min-width: 0; }
    .membership-form label { display: block; margin-block: .75rem; }
    .membership-form input, .membership-form select { display: block; max-width: 100%; }
    .recovery { margin-block-start: 1rem; }
  `],
})
export class ConsolidationGroupMembership {
  private readonly api = inject(Api);
  private readonly session = inject(SessionService);
  private readonly destroy = inject(DestroyRef);
  readonly groupId = input.required<string>();
  private readonly owner = computed(() => {
    const actor = this.session.current();
    return actor?.staff ? `${actor.firmId}:${actor.userId}:${actor.generation}:${this.session.invalidation()}` : null;
  });
  private readonly perimeter = computed(() => ({ groupId: this.groupId(), owner: this.owner() }));
  readonly page = linkedSignal({ source: this.perimeter, computation: () => 0 });
  readonly clientSearch = linkedSignal({ source: this.perimeter, computation: () => '' });
  readonly validationMessage = linkedSignal({ source: this.perimeter, computation: () => '' });
  readonly draft = linkedSignal({
    source: this.perimeter,
    computation: () => ({
      clientId: '', effectiveFrom: new Date().toISOString().slice(0, 10), effectiveTo: '',
      controlMethod: 'CONTROLLED', ownershipPercent: '100', economicInterestPercent: '100', evidenceReference: '',
    }),
  });
  readonly submission = linkedSignal({
    source: this.owner,
    computation: () => ({
      command: new CommandState(this.api),
      messageGroupId: signal(''),
      pending: signal<PendingMembership | null>(null),
      checking: signal(false),
      error: signal(''),
    }),
  });
  readonly history = this.api.resource(() => {
    const groupId = this.groupId();
    return groupId && this.owner() ? `${membershipUrl(groupId)}?page=${this.page()}&pageSize=25` : null;
  }, (value, path) => {
    const workspace = decodeConsolidationGroupMembership(value, path);
    if (workspace.groupId !== this.groupId()) throw new DecodeRefusal('The membership history returned a different group.');
    return { workspace, perimeter: this.perimeter() };
  }, 'This group membership workspace is not available in the current firm and group grant.');
  readonly workspace = computed(() => {
    const projected = this.history.data();
    return projected?.perimeter === this.perimeter() ? projected.workspace : null;
  });
  readonly filteredClients = computed(() => {
    const clients = this.workspace()?.eligibleClients ?? [];
    const search = this.clientSearch().trim().toLocaleLowerCase();
    return search ? clients.filter(x => x.legalName.toLocaleLowerCase().includes(search)) : clients;
  });

  pageCount(w: MembershipWorkspace): number { return Math.max(1, Math.ceil(w.total / w.pageSize)); }
  changePage(page: number): void {
    const w = this.workspace();
    if (w && page >= 0 && page < this.pageCount(w)) this.page.set(page);
  }
  periodState(row: MembershipRow): string {
    const today = new Date().toISOString().slice(0, 10);
    if (row.effectiveFrom > today) return 'Future';
    if (row.effectiveTo !== null && row.effectiveTo < today) return 'Historical';
    return 'Current';
  }

  async addMember(): Promise<void> {
    this.validationMessage.set('');
    const submission = this.submission();
    const { command } = submission;
    const w = this.workspace();
    if (!w?.canAddMember || command.busy() || command.uncertain()) return;
    const draft = this.draft();
    const from = draft.effectiveFrom.trim();
    const to = draft.effectiveTo.trim() || null;
    const ownership = percentagePoints(draft.ownershipPercent);
    const economic = percentagePoints(draft.economicInterestPercent);
    if (!draft.clientId || !isDate(from) || to !== null && !isDate(to) ||
        to !== null && to < from || !draft.controlMethod.trim() || draft.controlMethod.trim().length > 100 ||
        ownership === null || economic === null || !draft.evidenceReference.trim() || draft.evidenceReference.trim().length > 2000) {
      this.validationMessage.set('Choose a same-firm legal entity, valid non-overlapping dates, percentages from 0 to 100 with at most six decimal places, a control method and evidence reference.');
      return;
    }
    const intent: MembershipIntent = {
      clientId: draft.clientId, effectiveFrom: from, effectiveTo: to,
      controlMethod: draft.controlMethod.trim(), ownershipPercent: ownership,
      economicInterestPercent: economic, evidenceReference: draft.evidenceReference.trim(),
    };
    const groupId = w.groupId;
    submission.messageGroupId.set(groupId);
    submission.pending.set({ groupId, intent });
    const accepted = await command.run(membershipUrl(groupId), intent, 'Membership approved and saved.', () => {
      submission.pending.set(null);
      if (!this.destroy.destroyed && this.submission() === submission && this.groupId() === groupId)
        this.resetPageAndReload();
    });
    if (!accepted && !command.uncertain()) submission.pending.set(null);
  }

  async recoverMembership(): Promise<void> {
    const submission = this.submission();
    const { command, pending, checking, error } = submission;
    const original = pending();
    if (!this.owner() || !original || !command.uncertain() || checking()) return;
    const { groupId, intent } = original;
    checking.set(true);
    error.set('');
    const filter = `?page=0&pageSize=25&clientId=${encodeURIComponent(intent.clientId)}&effectiveFrom=${encodeURIComponent(intent.effectiveFrom)}`;
    try {
      const saved = await this.api.get(membershipUrl(groupId) + filter, decodeConsolidationGroupMembership);
      if (this.destroy.destroyed || this.submission() !== submission) return;
      if (saved.groupId !== groupId) {
        error.set('The response did not match the original group. The outcome remains unknown.');
      } else if (saved.members.some(row => sameIntent(row, intent))) {
        command.uncertain.set(false);
        command.failed.set(false);
        command.message.set('The exact submitted membership was found in the original group history.');
        submission.messageGroupId.set('');
        pending.set(null);
        if (this.groupId() === groupId) this.resetPageAndReload();
      } else {
        error.set('No exact matching membership is visible yet. The command outcome remains unknown; do not submit it again. Refresh and review the group history before any further action.');
      }
    } catch (problem) {
      error.set(problem instanceof Error ? problem.message : 'The saved membership could not be checked. The command remains fenced.');
    } finally {
      checking.set(false);
    }
  }

  private resetPageAndReload(): void {
    if (this.page() === 0) this.history.reload();
    else this.page.set(0);
  }
}
