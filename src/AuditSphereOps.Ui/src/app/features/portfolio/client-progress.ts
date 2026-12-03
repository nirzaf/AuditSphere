import { Component, computed, effect, inject, input, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { MatButton, MatButtonModule } from '@angular/material/button';
import { Resource } from '../../core/api';
import { CodeLabelPipe, StateBlock, StatusChip, UtcTimePipe } from '../../core/ui';
import { WorkspaceAvailability } from '../../core/workspace-availability';
import { ProgressSummary, progressResource } from '../practice/engagement-progress';
import {
  ClientProgressDetail, ClientProgressLocation, ClientProgressPage, PortfolioNavigation, decodeClientProgress,
  decodeClientProgressEngagements, progressDate,
} from './portfolio-contracts';

const endpoint = '/api/ui/portfolio/client-progress';

function progressQuery(location: ClientProgressLocation, page: number): string {
  const query = new URLSearchParams({
    search: location.search, clientState: location.clientState, page: String(page), pageSize: '10',
  });
  for (const key of ['service', 'periodFrom', 'periodTo'] as const) {
    const value = location[key];
    if (value !== null) query.set(key, value);
  }
  return query.toString();
}

@Component({
  selector: 'audit-client-progress-tracker',
  imports: [FormsModule, RouterLink, MatButtonModule, CodeLabelPipe, StateBlock, StatusChip, UtcTimePipe, ProgressSummary],
  templateUrl: './client-progress.html',
  styleUrl: './client-progress.scss',
})
export class ClientProgressTracker {
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly availability = inject(WorkspaceAvailability);
  private readonly navigation = inject(PortfolioNavigation);
  private readonly accessLost = () => {
    this.navigation.forget();
    this.availability.invalidate();
    void this.router.navigate([], { relativeTo: this.route, queryParams: { view: 'progress' }, replaceUrl: true });
  };
  readonly workspace = this.availability.current;
  readonly canOpenPipeline = computed(() => this.workspace()?.destinations.includes('pipeline') === true);
  readonly location = input.required<ClientProgressLocation | null>();
  model = { search: '', clientState: 'current', service: '', periodFrom: '', periodTo: '' };

  private readonly listUrl = computed(() => {
    const location = this.location();
    return location ? endpoint + '?' + progressQuery(location, location.page) : null;
  });
  private readonly clientUrl = computed<string | null>(() => {
    const location = this.location();
    const selected = location?.selected;
    return location && selected && this.hasMatchingClient(selected)
      ? endpoint + '/' + selected + '/engagements?' + progressQuery(location, location.engagementPage)
      : null;
  });
  readonly list: Resource<ClientProgressPage> = progressResource(this.listUrl, value => {
    const location = this.location();
    if (!location) throw new Error('Invalid progress filters');
    return decodeClientProgress(value, location);
  }, 'Client progress is unavailable in your current scope.', {
    refreshRelated: () => { this.details.reload(); }, onForbidden: this.accessLost,
  });
  readonly details: Resource<ClientProgressDetail> = progressResource(this.clientUrl, value => {
    const location = this.location();
    if (!location?.selected) throw new Error('No selected client');
    return decodeClientProgressEngagements(value, location);
  }, 'Matching engagement details are unavailable.', { poll: false, onForbidden: this.accessLost });

  constructor() {
    effect(() => {
      const location = this.location();
      untracked(() => {
        this.model = {
          search: location?.search ?? '', clientState: location?.clientState ?? 'current',
          service: location?.service ?? '', periodFrom: location?.periodFrom ?? '', periodTo: location?.periodTo ?? '',
        };
      });
    });
    effect(() => {
      const selected = this.location()?.selected;
      if (selected && this.workspace() && (this.list.error() || this.list.data() && !this.hasMatchingClient(selected))) {
        untracked(() => void this.go({ selected: null, engagementPage: null }, true));
      }
    });
  }

  private hasMatchingClient(clientId: string): boolean {
    return this.list.data()?.items.some(row => row.clientId === clientId && row.visibleEngagementCount > 0) ?? false;
  }

  invalidDates(): boolean {
    const { periodFrom, periodTo } = this.model;
    return (!!periodFrom && !progressDate(periodFrom)) ||
      (!!periodTo && !progressDate(periodTo)) || (!!periodFrom && !!periodTo && periodFrom > periodTo);
  }

  apply(): void {
    const { search, clientState, service, periodFrom, periodTo } = this.model;
    if (search.length > 100 || this.invalidDates()) return;
    void this.router.navigate([], { relativeTo: this.route, queryParams: {
      view: 'progress', search: search.trim() || null, clientState, service: service || null,
      periodFrom: periodFrom || null, periodTo: periodTo || null,
    } });
  }

  reset(): void {
    void this.router.navigate([], { relativeTo: this.route, queryParams: { view: 'progress' } });
  }

  showClient(clientId: string): void {
    const selected = this.location()?.selected === clientId ? null : clientId;
    void this.go({ selected, engagementPage: null });
  }

  pageClients(page: number, focusTarget: HTMLElement): void {
    if (page >= 0 && page <= 10000) {
      focusTarget.focus();
      void this.go({ page, selected: null, engagementPage: null });
    }
  }

  pageEngagements(page: number, focusTarget: MatButton): void {
    if (page >= 0 && page <= 10000) {
      focusTarget.focus();
      void this.go({ engagementPage: page });
    }
  }

  private go(queryParams: Record<string, string | number | null>, replaceUrl = false): Promise<boolean> {
    return this.router.navigate([], { relativeTo: this.route, queryParamsHandling: 'merge', queryParams, replaceUrl });
  }
}
