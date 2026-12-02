import { Component, computed, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { MatButtonModule } from '@angular/material/button';
import { Api } from '../../core/api';
import { arr, bool, guid, obj, oneOf, str } from '../../core/decode';
import { StateBlock } from '../../core/ui';

const groupLabels = {
  TRANSACTIONS: 'Journal indicators',
  MOVEMENTS: 'Financial movements',
  EVIDENCE: 'Outstanding evidence',
  REVIEWS: 'Unresolved findings and review points',
} as const;
const matchingSources = {
  TRANSACTIONS: ['JOURNAL_RISK'],
  MOVEMENTS: ['ANALYTICAL'],
  EVIDENCE: ['TASK'],
  REVIEWS: ['FINDING', 'REVIEW_POINT'],
} as const;
const suggestion = obj({
  sourceId: guid,
  sourceKind: oneOf('JOURNAL_RISK', 'ANALYTICAL', 'TASK', 'FINDING', 'REVIEW_POINT'),
  subject: str(300), observation: str(500), nextStep: str(500),
});
const page = obj({
  engagementId: guid, canOpenGeneralLedger: bool,
  groups: arr(obj({ category: oneOf('TRANSACTIONS', 'MOVEMENTS', 'EVIDENCE', 'REVIEWS'),
    isPartial: bool, items: arr(suggestion, 10) }), 4),
});
type Suggestion = ReturnType<typeof suggestion>;

export function decodeInvestigations(value: unknown, path: string, engagementId: string) {
  const result = page(value, path);
  if (result.engagementId !== engagementId || new Set(result.groups.map(group => group.category)).size !== result.groups.length ||
      result.groups.some(group => {
        const sources: readonly string[] = matchingSources[group.category];
        return group.items.some(item => !sources.includes(item.sourceKind)) ||
          new Set(group.items.map(item => `${item.sourceKind}/${item.sourceId}`)).size !== group.items.length;
      })) throw new Error('Investigation sources did not match this engagement.');
  return result;
}

@Component({
  selector: 'audit-fieldwork-investigations',
  imports: [RouterLink, MatButtonModule, StateBlock],
  template: `
    <details class="panel" (toggle)="expanded.set(disclosure.open)" #disclosure>
      <summary>Investigation suggestions</summary>
      @if (expanded()) {
        <p>Suggestions use recorded evidence for this engagement. Review the source before deciding what to do.</p>
        <button mat-button type="button" (click)="data.reload()" [disabled]="data.loading()">Refresh suggestions</button>
        <audit-state [loading]="data.loading()" [error]="data.error()" label="investigation suggestions" />
        @if (current(); as result) {
          @if (result.canOpenGeneralLedger) {
            <p><a [routerLink]="['/app/engagements', result.engagementId, 'general-ledger']">Open general ledger analysis</a></p>
          }
          @if (!result.groups.length) { <p>No suggestion categories are available in your current scope.</p> }
          @for (group of result.groups; track group.category) {
            <section [attr.aria-labelledby]="'investigations-' + group.category">
              <h3 [id]="'investigations-' + group.category">{{ labels[group.category] }}</h3>
              @if (group.isPartial) { <p>This list shows a limited set. Check the source workspace for more records.</p> }
              @if (!group.items.length) { <p>No suggestions in the evaluated records.</p> }
              @else {
                <ul>
                  @for (item of group.items; track item.sourceKind + item.sourceId) {
                    <li>
                      <strong>{{ item.subject }}</strong>
                      <p>{{ item.observation }}</p>
                      <p>{{ item.nextStep }}</p>
                      <a [routerLink]="sourceRoute(item)" [queryParams]="item.sourceKind === 'TASK' ? { engagementId: result.engagementId, taskId: item.sourceId } : null"
                        [attr.aria-label]="'Open source for ' + item.subject">Open source</a>
                    </li>
                  }
                </ul>
              }
            </section>
          }
        }
      }
    </details>`,
  styles: [`
    :host { display: block; min-inline-size: 0; }
    summary { font-weight: 600; cursor: pointer; }
    section { margin-block-start: 1rem; overflow-wrap: anywhere; }
    ul { padding-inline-start: 1.25rem; }
    li { padding-block: .5rem; }
    li p { margin-block: .25rem; }
  `],
})
export class FieldworkInvestigations {
  readonly engagementId = input.required<string>();
  readonly expanded = signal(false);
  readonly labels = groupLabels;
  readonly data = inject(Api).resource(() => this.expanded() ?
    `/api/ui/engagements/${this.engagementId()}/fieldwork/investigations` : null,
  (raw, path) => decodeInvestigations(raw, path, this.engagementId()));
  readonly current = computed(() => {
    const result = this.data.data();
    return result?.engagementId === this.engagementId() ? result : null;
  });

  sourceRoute(item: Suggestion): string[] {
    switch (item.sourceKind) {
      case 'JOURNAL_RISK':
      case 'ANALYTICAL': return ['/app/accounting/evidence', item.sourceKind, item.sourceId];
      case 'TASK': return ['/app/work'];
      case 'FINDING': return ['/app/findings', item.sourceId];
      case 'REVIEW_POINT': return ['/app/reviews', item.sourceId];
    }
  }
}
