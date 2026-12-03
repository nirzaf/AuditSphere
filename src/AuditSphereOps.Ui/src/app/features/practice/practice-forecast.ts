import { Component, inject, linkedSignal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { arr, bool, date, dec, decode, guid, int, nat, nullable, obj, oneOf, str, text } from '../../core/decode';
import { SessionService } from '../../core/session';
import { CodeLabelPipe, MoneyPipe, StateBlock } from '../../core/ui';
import { progressResource } from './engagement-progress';

const limitations = {
  NO_TASKS: 'No recorded task plan',
  TASK_LIMIT: 'The plan exceeds the evaluation limit',
  TIME_LIMIT: 'Approved time exceeds the evaluation limit',
  MISSING_ESTIMATES: 'Some open tasks have no effort estimate',
  MISSING_ASSIGNMENTS: 'Some remaining work needs a current assignee',
  COST_INCOMPLETE: 'Staff cost rates, currencies or effort are incomplete',
  NO_UNAMBIGUOUS_FEE: 'An agreed fee could not be established',
} as const;
const forecastShape = obj({
  asOfDateUtc: date, pageSize: nat, hasMore: bool, nextEngagementId: nullable(guid),
  items: arr(obj({
    engagementId: guid, label: text, currency: nullable(str(3)), remainingMinutes: nullable(nat),
    approvedMinutesToDate: nullable(nat), costToComplete: nullable(dec), projectedStaffCost: nullable(dec),
    projectedContribution: nullable(dec), budgetOverrunMinutes: nullable(int),
    limitations: arr(oneOf('NO_TASKS', 'TASK_LIMIT', 'TIME_LIMIT', 'MISSING_ESTIMATES', 'MISSING_ASSIGNMENTS',
      'COST_INCOMPLETE', 'NO_UNAMBIGUOUS_FEE'), 7),
    resources: arr(obj({ role: str(100), knownRemainingMinutes: nat, unstaffedMinutes: nat, tasksWithoutEstimate: nat }), 500),
  }), 25),
});
export function decodeForecast(value: unknown, after: string | null) {
  const page = decode(forecastShape, value);
  const ids = page.items.map(item => item.engagementId.toLowerCase());
  const cursor = after?.toLowerCase() ?? '';
  if (page.pageSize !== 25 || page.hasMore !== (page.nextEngagementId !== null) ||
      (page.hasMore && (ids.length !== page.pageSize || page.nextEngagementId?.toLowerCase() !== ids.at(-1))) ||
      ids.some((id, index) => id <= (ids[index - 1] ?? cursor)) ||
      page.items.some(item => item.resources.some(r => r.unstaffedMinutes > r.knownRemainingMinutes) ||
        (item.currency === null && [item.projectedStaffCost, item.costToComplete, item.projectedContribution].some(n => n !== null))))
    throw new Error('Unsupported engagement forecast.');
  return page;
}

@Component({
  selector: 'audit-practice-forecast',
  imports: [MatButtonModule, CodeLabelPipe, MoneyPipe, StateBlock],
  template: `
    <section class="panel" aria-labelledby="forecast-heading">
      <h2 #forecastHeading id="forecast-heading" tabindex="-1">Profitability forecast</h2>
      <p>Estimates for active engagements combine approved time through the current UTC date with the recorded effort on open tasks. Projected contribution uses the agreed fee and staff cost. The forecast creates no billing or ledger entries.</p>
      <button matButton type="button" (click)="view.reload()" [disabled]="view.loading()">Refresh forecast</button>
      <audit-state [loading]="view.loading()" [error]="view.error()" label="profitability forecast" />
      @if (view.data(); as result) {
        <p role="status">Evaluated <time [attr.datetime]="result.asOfDateUtc">{{ result.asOfDateUtc }}</time> (UTC) · {{ result.items.length }} active engagements on this page</p>
        @for (item of result.items; track item.engagementId) {
          <article class="forecast-row">
            <h3>{{ item.label }}</h3>
            <dl class="forecast-metrics">
              <div><dt>Estimated remaining</dt><dd>{{ hours(item.remainingMinutes) }}</dd></div>
              <div><dt>Approved time to date</dt><dd>{{ hours(item.approvedMinutesToDate) }}</dd></div>
              <div><dt>Estimated cost to complete</dt><dd>{{ item.costToComplete === null ? 'Unavailable' : item.currency + ' ' + (item.costToComplete | money:'exact') }}</dd></div>
              <div><dt>Projected total staff cost</dt><dd>{{ item.projectedStaffCost === null ? 'Unavailable' : item.currency + ' ' + (item.projectedStaffCost | money:'exact') }}</dd></div>
              <div><dt>Forecast contribution</dt><dd>{{ item.projectedContribution === null ? 'Unavailable' : item.currency + ' ' + (item.projectedContribution | money:'exact') }}</dd></div>
              <div><dt>Estimated budget variance</dt><dd>
                @if (item.budgetOverrunMinutes === null) { Unavailable }
                @else if (item.budgetOverrunMinutes === 0) { On budget }
                @else { {{ hours(item.budgetOverrunMinutes < 0 ? -item.budgetOverrunMinutes : item.budgetOverrunMinutes) }}
                  {{ item.budgetOverrunMinutes > 0 ? 'over budget' : 'under budget' }} }
              </dd></div>
            </dl>
            @if (item.limitations.length) {
              <ul class="limitations" aria-label="Forecast limitations">@for (key of item.limitations; track key) { <li>{{ limitations[key] }}</li> }</ul>
            }
            @if (item.resources.length) {
              <details><summary>Resource requirements</summary>
                <ul>@for (resource of item.resources; track resource.role) {
                  <li>{{ resource.role | codeLabel }} · {{ hours(resource.knownRemainingMinutes) }} estimated ·
                    {{ hours(resource.unstaffedMinutes) }} unstaffed
                    @if (resource.tasksWithoutEstimate) { · {{ resource.tasksWithoutEstimate }} without an effort estimate }
                  </li>
                }</ul>
              </details>
            }
          </article>
        } @empty {
          <p>{{ after() ? 'No further forecasts are available. Return to the first page to check current engagements.' : 'No active engagements are available for forecasting.' }}</p>
        }
        <nav aria-label="Forecast pages">
          <button matButton type="button" [disabled]="!after() || view.loading()" (click)="forecastHeading.focus(); after.set(null)">First forecasts</button>
          @if (result.nextEngagementId) {
            <button matButton type="button" [disabled]="view.loading()" (click)="forecastHeading.focus(); after.set(result.nextEngagementId)">Next forecasts</button>
          }
        </nav>
      }
    </section>
  `,
  styles: [`
    :host { display: block; min-inline-size: 0; }
    .forecast-row { padding-block: 1rem; border-block-start: 1px solid var(--as-line); overflow-wrap: anywhere; }
    .forecast-metrics { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 11rem), 1fr)); gap: .75rem; }
    .forecast-metrics dd { margin: .25rem 0 0; font-weight: 600; }
    .limitations { color: var(--as-text-muted); }
  `],
})
export class PracticeForecast {
  private readonly session = inject(SessionService);
  readonly after = linkedSignal({
    source: this.session.staffScopeKey,
    computation: (): string | null => null,
  });
  readonly limitations = limitations;
  readonly view = progressResource(() => {
    const after = this.after();
    return '/api/ui/practice/forecasts' + (after ? '?afterEngagementId=' + after : '');
  }, value => decodeForecast(value, this.after()),
  'Forecasts require a current firm-wide Partner, Administrator, or Finance Manager assignment.', { poll: false });

  hours(minutes: number | null): string {
    if (minutes === null) return 'Unavailable';
    return `${Math.floor(minutes / 60)} h ${minutes % 60} min`;
  }
}
