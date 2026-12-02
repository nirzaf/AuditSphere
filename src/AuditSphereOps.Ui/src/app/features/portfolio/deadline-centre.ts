import { Component, computed, inject, input } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { Router, RouterLink } from '@angular/router';
import { arr, bool, date, decode, guid, instant, nat, nullable, obj, oneOf, str, text } from '../../core/decode';
import { CodeLabelPipe, StateBlock, UtcTimePipe } from '../../core/ui';
import { WorkspaceAvailability } from '../../core/workspace-availability';
import { progressResource } from '../practice/engagement-progress';
import { deadlineModes, DeadlineCentreLocation, PortfolioNavigation } from './portfolio-contracts';

const deadlineKinds = ['TASK_DUE', 'FIELDWORK_START', 'DRAFT_REPORT', 'FINAL_REPORT', 'STATUTORY_CUTOFF'] as const;
const calendarShape = obj({
  asOfDateUtc: date, throughDateUtc: date, days: nat, timing: oneOf('all', 'overdue', 'upcoming'), page: nat, hasMore: bool,
  items: arr(obj({ sourceId: guid, engagementId: guid, clientId: guid, clientName: text, serviceRoute: str(100),
    periodStart: str(25), periodEnd: str(25), kind: oneOf(...deadlineKinds), title: text, date, staffName: nullable(str(200)) }), 25),
});
export function decodeDeadlineCalendar(value: unknown, expected: DeadlineCentreLocation) {
  const data = decode(calendarShape, value);
  const ids = new Set(data.items.map(item => item.kind + item.sourceId));
  if (data.days !== expected.days || data.timing !== expected.timing || data.page !== expected.page ||
      ids.size !== data.items.length || data.throughDateUtc < data.asOfDateUtc || data.hasMore && data.items.length !== 25 ||
      data.items.some(item => item.date > data.throughDateUtc ||
        (data.timing === 'overdue' && item.date >= data.asOfDateUtc) ||
        (data.timing === 'upcoming' && item.date < data.asOfDateUtc)))
    throw new Error('Wrong deadline calendar page.');
  return data;
}

const exceptionShape = obj({ view: str(30), hasMore: bool, tasks: arr(obj({
  taskId: guid, engagementId: guid, clientName: text, engagementServiceRoute: str(100), engagementPeriod: str(80),
  title: text, assigneeDisplayName: nullable(str(200)), dueDate: nullable(date),
}), 25) });
const approvalsShape = obj({ hasMore: bool, reviews: arr(obj({
  resultId: guid, engagementId: guid, clientName: text, serviceRoute: str(100), engagementPeriod: str(80),
  procedureTitle: text, preparedByDisplayName: str(200), submittedAt: instant,
}), 25) });

const workFilters = { holds: 'ON_HOLD', client: 'WAITING_FOR_CLIENT', rework: 'CHANGES_REQUIRED', review: 'UNDER_REVIEW' } as const;
const labels = { calendar: 'Calendar', holds: 'Task holds', client: 'Waiting for client', rework: 'Rework required',
  review: 'Under review', approvals: 'Pending procedure approvals' } as const;

@Component({
  selector: 'audit-deadline-centre',
  imports: [RouterLink, MatButtonModule, MatFormFieldModule, MatInputModule, StateBlock, CodeLabelPipe, UtcTimePipe],
  templateUrl: './deadline-centre.html',
  styles: [`
    :host { display: block; }
    form, nav, .calendar-filters { display: flex; gap: .5rem; flex-wrap: wrap; align-items: center; }
    nav { margin-block: .75rem; }
    a[aria-current='page'] { font-weight: 650; text-decoration: underline; text-underline-offset: .2em; }
    .calendar-filters > * { min-inline-size: 0; max-inline-size: 100%; }
    .deadline-list { list-style: none; margin: 1rem 0; padding: 0; }
    .deadline-row { display: grid; grid-template-columns: minmax(8rem, .7fr) minmax(0, 2fr) minmax(10rem, 1fr);
      gap: .75rem; align-items: start; padding: .75rem 0; border-block-end: 1px solid var(--as-line); }
    .deadline-row > * { min-inline-size: 0; overflow-wrap: anywhere; }
    .deadline-row p { margin: .25rem 0; }
    .past { color: var(--mat-sys-error); }
    @media (max-width: 650px) { .deadline-row { grid-template-columns: 1fr; gap: .25rem; } }
  `],
})
export class DeadlineCentre {
  private readonly router = inject(Router);
  private readonly navigation = inject(PortfolioNavigation);
  private readonly availability = inject(WorkspaceAvailability);
  readonly location = input.required<DeadlineCentreLocation | null>();
  readonly modes = deadlineModes;
  readonly labels = labels;
  readonly workFilter = computed(() => {
    const mode = this.location()?.mode;
    return mode && mode !== 'calendar' && mode !== 'approvals' ? workFilters[mode] : null;
  });
  readonly canOpenPackageQueue = computed(() => this.availability.current()?.destinations?.includes('reviews') === true);
  readonly calendar = progressResource(() => {
    const q = this.location();
    return q?.mode === 'calendar' ? '/api/ui/portfolio/deadlines?' + new URLSearchParams({
      days: String(q.days), timing: q.timing, page: String(q.page),
    }) : null;
  }, value => {
    const q = this.location();
    if (q?.mode !== 'calendar') throw new Error('Calendar filter changed.');
    return decodeDeadlineCalendar(value, q);
  }, 'The deadline calendar is unavailable in your current engagement scope.');
  readonly exceptions = progressResource(() => {
    const view = this.workFilter();
    return view ? '/api/ui/work/tasks?' + new URLSearchParams({ view, pageSize: '25' }) : null;
  }, value => {
    const data = decode(exceptionShape, value);
    if (data.view !== this.workFilter() || new Set(data.tasks.map(task => task.taskId)).size !== data.tasks.length)
      throw new Error('Wrong work queue view.');
    return data;
  }, 'This work queue is unavailable in your current assignments.');
  readonly approvals = progressResource(() => this.location()?.mode === 'approvals' ? '/api/ui/work/reviews?pageSize=25' : null,
    value => {
      const data = decode(approvalsShape, value);
      if (new Set(data.reviews.map(review => review.resultId)).size !== data.reviews.length)
        throw new Error('Duplicate review result.');
      return data;
    }, 'Procedure approvals are unavailable in your current reviewer scope.');

  go(page: number, days = String(this.location()?.days ?? 30), timing = this.location()?.timing ?? 'all'): void {
    void this.router.navigate(['/app'], { queryParams: { view: 'deadlines', days, timing, page: page || null } });
  }

  remember(): void {
    const q = this.location();
    if (q) this.navigation.remember(q);
  }
}
