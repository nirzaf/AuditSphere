import { Component, computed, effect, inject, input, signal } from '@angular/core';
import { FormField, form, maxLength } from '@angular/forms/signals';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { Router, RouterLink } from '@angular/router';
import { CodeLabelPipe, MoneyPipe, StateBlock } from '../../core/ui';
import { progressResource } from '../practice/engagement-progress';
import { AnnualRenewalLocation, decodeAnnualRenewals } from './portfolio-contracts';

const RENEWAL_ACCESS_DENIED = 'Annual renewals require current client-wide or firm-wide engagement preparation access.';
const TEMPORARY_READ_FAILURE = 'Temporarily unavailable. Retry shortly.';

@Component({
  selector: 'audit-annual-renewals',
  imports: [RouterLink, FormField, MatButtonModule, MatFormFieldModule, MatInputModule, CodeLabelPipe, MoneyPipe, StateBlock],
  templateUrl: './annual-renewals.html',
  styles: [`
    :host { display: block; }
    form, nav { display: flex; flex-wrap: wrap; align-items: center; gap: .5rem; }
    mat-form-field { flex: 1 1 16rem; max-inline-size: 24rem; min-inline-size: 0; }
    .renewal-counts { display: flex; flex-wrap: wrap; gap: .5rem 1.5rem; margin-block: 1rem; }
    .renewal-counts dd { margin: 0; font-weight: 600; }
    .table-scroll { margin-block: .5rem 1rem; }
    table { min-inline-size: 52rem; }
    th, td { vertical-align: top; }
    .record-name { max-inline-size: 18rem; overflow-wrap: anywhere; }
    .renewal-status { font-weight: 600; }
    .renewal-status[data-status='OVERDUE'], .renewal-status[data-status='OVERLAP'] { color: var(--mat-sys-error); }
  `],
})
export class AnnualRenewals {
  private readonly router = inject(Router);
  readonly location = input.required<AnnualRenewalLocation | null>();
  readonly model = signal<{ search: string; status: AnnualRenewalLocation['status'] }>({ search: '', status: 'all' });
  readonly fields = form(this.model, p => maxLength(p.search, 100));
  readonly labels = { OVERDUE: 'Overdue', DUE_TODAY: 'Due today', UPCOMING: 'Upcoming',
    EXISTS: 'Next period exists', OVERLAP: 'Period overlap' } as const;
  readonly view = progressResource(() => {
    const query = this.location();
    return query ? '/api/ui/portfolio/renewals?' + new URLSearchParams({ search: query.search,
      status: query.status, page: String(query.page) }) : null;
  }, value => {
    const query = this.location();
    if (!query) throw new Error('Renewal view changed.');
    return decodeAnnualRenewals(value, query);
  }, 'Annual renewal information is unavailable in your current scope.', { forbiddenMessage: RENEWAL_ACCESS_DENIED });
  readonly accessDenied = computed(() => this.view.error() === RENEWAL_ACCESS_DENIED);
  readonly retryable = computed(() => this.view.error() === TEMPORARY_READ_FAILURE);

  constructor() {
    effect(() => {
      const location = this.location();
      this.model.set({ search: location?.search ?? '', status: location?.status ?? 'all' });
    });
  }

  apply(event: Event): void {
    event.preventDefault();
    if (this.fields().valid()) this.go(0, this.model().search.trim(), this.model().status);
  }

  go(page: number, search = this.location()?.search ?? '', status = this.location()?.status ?? 'all'): void {
    void this.router.navigate(['/app'], { queryParams: { view: 'renewals', search: search || null,
      status: status === 'all' ? null : status, page: page || null } });
  }
}
