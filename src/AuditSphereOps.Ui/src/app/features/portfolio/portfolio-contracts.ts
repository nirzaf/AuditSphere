import { Injectable, inject } from '@angular/core';
import { SessionService } from '../../core/session';
import { arr, bool, date, dec, decode, guid, instant, nat, nullable, obj, oneOf, str } from '../../core/decode';
import { decodeEngagementProgress } from '../practice/engagement-progress';
export { decodeWorkspaceContextChoices as decodeContextPage } from '../../core/workspace-context-contracts';
export type { WorkspaceContextChoicesPage as PortfolioContextPage } from '../../core/workspace-context-contracts';

export interface ClientRow { id: string; name: string; engagements: number; isArchived: boolean; }
export interface PortfolioPage { items: ClientRow[]; total: number; page: number; pageSize: number; }
const pageDecoder = obj({ items: arr(obj({ id: guid, name: str(2000), engagements: nat, isArchived: bool }), 100), total: nat, page: nat, pageSize: nat });
export function decodePortfolio(value: unknown): PortfolioPage {
  const v = decode(pageDecoder, value);
  if (v.page > 10000 || v.pageSize < 1 || v.pageSize > 100 || v.items.length > v.pageSize || v.items.length > v.total)
    throw new Error('Invalid page bounds');
  return v;
}

const revision = (v: unknown): string => {
  if (typeof v !== 'string' || !/^[1-9][0-9]{0,18}$/.test(v)) throw new Error('Invalid exact revision');
  return v;
};
const workspaceDecoder = obj({
  search: str(100), clients: (v: unknown) => decodePortfolio(v),
  metrics: obj({ clients: nat, engagements: nat, openHolds: nat, pendingOperations: nat, readyCandidates: nat, issuedReleases: nat }),
  hasActiveMicrosoftConfiguration: bool, recentLimit: nat, candidateTotal: nat, packageTotal: nat,
  candidates: arr(obj({ id: guid, clientId: guid, engagementId: guid, clientName: str(2000), targetKind: str(50), targetRevision: revision, status: str(200), createdAt: instant }), 25),
  packages: arr(obj({ id: guid, clientId: guid, engagementId: guid, clientName: str(2000), framework: str(200), periodStart: str(100), periodEnd: str(100), status: str(200) }), 25),
});
export function decodePortfolioWorkspace(value: unknown) {
  const v = decode(workspaceDecoder, value);
  if (v.recentLimit !== 25 || v.candidates.length > v.candidateTotal || v.packages.length > v.packageTotal ||
    v.clients.total > v.metrics.clients || v.metrics.readyCandidates > v.candidateTotal)
    throw new Error('Invalid portfolio bounds');
  return v;
}
/** Paging only the already authorized recent window; never requests or implies a larger record set. */
export function portfolioWindow<T>(rows: readonly T[], requestedPage: number, pageSize: number) {
  if (rows.length > 25 || !Number.isSafeInteger(requestedPage) || requestedPage < 0 || (pageSize !== 10 && pageSize !== 25))
    throw new Error('Invalid recent window');
  const page = Math.min(requestedPage, Math.max(0, Math.ceil(rows.length / pageSize) - 1));
  return { items: rows.slice(page * pageSize, (page + 1) * pageSize), total: rows.length, page, pageSize };
}
interface PortfolioOverviewLocation { search: string; page: number; pageSize: number; selected: string | null; view?: never; }
export interface ClientProgressFilter {
  search: string;
  clientState: 'current' | 'archived' | 'all';
  service: string | null;
  periodFrom: string | null;
  periodTo: string | null;
}
export interface ClientProgressLocation extends ClientProgressFilter {
  view: 'progress';
  page: number;
  pageSize: 10;
  selected: string | null;
  engagementPage: number;
}
const renewalStatuses = ['OVERDUE', 'DUE_TODAY', 'UPCOMING', 'EXISTS', 'OVERLAP'] as const;
type RenewalStatus = typeof renewalStatuses[number];
export interface AnnualRenewalLocation {
  view: 'renewals'; search: string; status: RenewalStatus | 'all'; page: number; pageSize: 25; selected: null;
}
export const deadlineModes = ['calendar', 'holds', 'client', 'rework', 'review', 'approvals'] as const;
export interface DeadlineCentreLocation {
  view: 'deadlines'; mode: typeof deadlineModes[number]; days: 7 | 30 | 90; timing: 'all' | 'overdue' | 'upcoming';
  search: ''; page: number; pageSize: 25; selected: null;
}
export type PortfolioLocation = PortfolioOverviewLocation | ClientProgressLocation | AnnualRenewalLocation | DeadlineCentreLocation;

const pageNumber = (value: string): number | null =>
  /^(0|[1-9][0-9]{0,4})$/.test(value) && Number(value) <= 10000 ? Number(value) : null;
const plain = (value: string) => !/[\x00-\x1f\x7f]/.test(value);
const serviceCode = (value: string) => value.length >= 2 && value.length <= 50 && value === value.trim() && plain(value);

export function progressDate(value: string): boolean {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(value) || value.startsWith('0000-')) return false;
  const parsed = new Date(value + 'T00:00:00Z');
  return !Number.isNaN(parsed.getTime()) && parsed.toISOString().slice(0, 10) === value;
}

export function portfolioLocation(get: (key: string) => string | null): PortfolioLocation | null {
  const search = get('search') ?? '', page = pageNumber(get('page') ?? '0'), selected = get('selected'), view = get('view');
  if (search.length > 100 || page === null || (view !== null && view !== 'progress' && view !== 'renewals' && view !== 'deadlines')) return null;
  if (view === 'deadlines') {
    const mode = deadlineModes.find(value => value === (get('mode') ?? 'calendar'));
    const timing = get('timing') ?? 'all', days = get('days') ?? '30';
    if (!mode || (days !== '7' && days !== '30' && days !== '90') ||
        (timing !== 'all' && timing !== 'overdue' && timing !== 'upcoming') || page > 1000) return null;
    return { view, mode, timing, days: Number(days) as DeadlineCentreLocation['days'], search: '', page, pageSize: 25, selected: null };
  }
  if (view === 'renewals') {
    const status = get('status') ?? 'all';
    if (!plain(search) || status !== 'all' && !renewalStatuses.some(value => value === status)) return null;
    return { view, search: search.trim(), status: status as AnnualRenewalLocation['status'], page, pageSize: 25, selected: null };
  }
  if (selected && !/^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(selected)) return null;
  if (view === 'progress') {
    const clientState = get('clientState') ?? 'current', service = get('service');
    const periodFrom = get('periodFrom'), periodTo = get('periodTo'), engagementPage = pageNumber(get('engagementPage') ?? '0');
    if (!plain(search) || (get('pageSize') ?? '10') !== '10' || engagementPage === null ||
        (clientState !== 'current' && clientState !== 'archived' && clientState !== 'all') ||
        (service !== null && !serviceCode(service)) ||
        (periodFrom !== null && !progressDate(periodFrom)) || (periodTo !== null && !progressDate(periodTo)) ||
        (periodFrom !== null && periodTo !== null && periodFrom > periodTo)) return null;
    return { view, search: search.trim(), page, pageSize: 10, selected: selected?.toLowerCase() ?? null,
      clientState, service, periodFrom, periodTo, engagementPage };
  }
  const size = get('pageSize') ?? '25';
  if (size !== '10' && size !== '25') return null;
  return { search: search.trim(), page, pageSize: Number(size), selected };
}

const renewalRow = obj({ clientId: guid, clientName: str(300), sourceEngagementId: guid, serviceRoute: str(50),
  sourcePeriodStart: date, sourcePeriodEnd: date, nextPeriodStart: date, nextPeriodEnd: date,
  status: oneOf(...renewalStatuses), priorFee: nullable(obj({ amount: dec, currency: str(3) })) });
const renewalPage = obj({ search: str(100), status: oneOf('all', ...renewalStatuses), page: nat, pageSize: nat, total: nat,
  asOfDate: date, throughDate: date, canReadPriorFees: bool,
  counts: obj({ overdue: nat, dueToday: nat, upcoming: nat, exists: nat, overlap: nat }), items: arr(renewalRow, 25) });
export function decodeAnnualRenewals(value: unknown, expected: AnnualRenewalLocation) {
  const data = decode(renewalPage, value);
  const counts = { OVERDUE: data.counts.overdue, DUE_TODAY: data.counts.dueToday, UPCOMING: data.counts.upcoming,
    EXISTS: data.counts.exists, OVERLAP: data.counts.overlap };
  const count = data.status === 'all' ? Object.values(counts).reduce((sum, value) => sum + value, 0) : counts[data.status];
  if (data.page !== expected.page || data.pageSize !== 25 || data.search !== expected.search || data.status !== expected.status ||
      data.total !== count || data.items.length !== Math.min(25, Math.max(0, data.total - data.page * 25)) ||
      !progressDate(data.asOfDate) || !progressDate(data.throughDate) || data.throughDate < data.asOfDate)
    throw new Error('Annual renewal response does not match the requested view.');
  const seen = new Set<string>();
  for (const row of data.items) {
    const key = `${row.clientId.toLowerCase()}:${row.serviceRoute}`;
    const dates = [row.sourcePeriodStart, row.sourcePeriodEnd, row.nextPeriodStart, row.nextPeriodEnd];
    if (seen.has(key) || !serviceCode(row.serviceRoute) || !dates.every(progressDate) ||
        dates[0] > dates[1] || dates[1] >= dates[2] || dates[2] > dates[3] || dates[2] > data.throughDate ||
        data.status !== 'all' && row.status !== data.status || counts[row.status] === 0 ||
        row.status === 'OVERDUE' && row.nextPeriodStart >= data.asOfDate ||
        row.status === 'DUE_TODAY' && row.nextPeriodStart !== data.asOfDate ||
        row.status === 'UPCOMING' && row.nextPeriodStart <= data.asOfDate ||
        row.priorFee && (!data.canReadPriorFees || !/^[A-Z]{3}$/.test(row.priorFee.currency)))
      throw new Error('Invalid annual renewal row.');
    seen.add(key);
  }
  return data;
}

const clientProgressFilter = obj({ search: str(100), clientState: oneOf('current', 'archived', 'all'),
  service: nullable(str(50)), periodFrom: nullable(date), periodTo: nullable(date) });
const progressRow = obj({ clientId: guid, clientName: str(300), isArchived: bool, visibleEngagementCount: nat,
  canOpenClient: bool, engagementPreview: arr(decodeEngagementProgress, 3), hasMoreEngagements: bool });
const progressPage = obj({ filter: clientProgressFilter, page: nat, pageSize: nat, totalClients: nat,
  totalVisibleEngagements: nat, zeroVisibleEngagementClients: nullable(nat), evaluatedAtUtc: instant,
  serviceOptions: arr(str(50), 100), items: arr(progressRow, 10) });
const progressDetail = obj({ clientId: guid, filter: clientProgressFilter, page: nat, pageSize: nat,
  totalVisibleEngagements: nat, evaluatedAtUtc: instant, items: arr(decodeEngagementProgress, 10) });
export type ClientProgressPage = ReturnType<typeof progressPage>;
export type ClientProgressDetail = ReturnType<typeof progressDetail>;

function checkProgressPageBasis(value: { filter: ClientProgressFilter; page: number; pageSize: number; evaluatedAtUtc: string },
  expected: ClientProgressLocation, page: number): void {
  const actual = value.filter;
  if (value.page !== page || page > 10000 || value.pageSize !== 10 ||
      !/(?:Z|\+00:00)$/.test(value.evaluatedAtUtc) || Number.isNaN(Date.parse(value.evaluatedAtUtc)) ||
      actual.search !== expected.search || actual.clientState !== expected.clientState ||
      actual.service !== expected.service || actual.periodFrom !== expected.periodFrom || actual.periodTo !== expected.periodTo)
    throw new Error('Progress response does not match the requested scope.');
}

function expectedPageLength(total: number, page: number): number {
  return Math.min(10, Math.max(0, total - page * 10));
}

export function decodeClientProgress(value: unknown, expected: ClientProgressLocation): ClientProgressPage {
  const p = decode(progressPage, value);
  checkProgressPageBasis(p, expected, expected.page);
  const filtered = expected.service !== null || expected.periodFrom !== null || expected.periodTo !== null;
  const engagementIds = new Set<string>();
  const clientIds = new Set<string>();
  if (p.items.length !== expectedPageLength(p.totalClients, p.page) || p.serviceOptions.some(s => !serviceCode(s)) ||
      new Set(p.serviceOptions).size !== p.serviceOptions.length ||
      (filtered ? p.zeroVisibleEngagementClients !== null : p.zeroVisibleEngagementClients === null) ||
      (p.zeroVisibleEngagementClients !== null && p.zeroVisibleEngagementClients > p.totalClients) ||
      (p.totalClients === 0 && p.totalVisibleEngagements !== 0))
    throw new Error('Invalid client progress totals.');
  let pageEngagements = 0;
  for (const row of p.items) {
    const id = row.clientId.toLowerCase();
    if (clientIds.has(id) || row.engagementPreview.length !== Math.min(3, row.visibleEngagementCount) ||
        row.hasMoreEngagements !== (row.visibleEngagementCount > row.engagementPreview.length) ||
        (filtered && row.visibleEngagementCount < 1) ||
        (expected.clientState === 'current' && row.isArchived) ||
        (expected.clientState === 'archived' && !row.isArchived))
      throw new Error('Invalid client progress row.');
    clientIds.add(id);
    pageEngagements += row.visibleEngagementCount;
    checkProgressRows(row.engagementPreview, id, expected, engagementIds);
  }
  if (pageEngagements > p.totalVisibleEngagements) throw new Error('Invalid visible engagement total.');
  return p;
}

export function decodeClientProgressEngagements(value: unknown, expected: ClientProgressLocation): ClientProgressDetail {
  const p = decode(progressDetail, value);
  checkProgressPageBasis(p, expected, expected.engagementPage);
  if (p.clientId.toLowerCase() !== expected.selected || p.items.length !== expectedPageLength(p.totalVisibleEngagements, p.page))
    throw new Error('Invalid client engagement page.');
  checkProgressRows(p.items, p.clientId.toLowerCase(), expected, new Set());
  return p;
}

function checkProgressRows(items: ClientProgressDetail['items'], clientId: string, filter: ClientProgressFilter, seen: Set<string>): void {
  for (const item of items) {
    const id = item.engagementId.toLowerCase();
    if (item.clientId.toLowerCase() !== clientId || seen.has(id) || item.steps.length > 0 ||
        (filter.service && item.serviceRoute !== filter.service) ||
        ((filter.periodFrom || filter.periodTo) && (!progressDate(item.periodStart) || !progressDate(item.periodEnd) ||
          item.periodStart > item.periodEnd || (filter.periodFrom && item.periodEnd < filter.periodFrom) ||
          (filter.periodTo && item.periodStart > filter.periodTo))))
      throw new Error('Invalid engagement progress summary.');
    seen.add(id);
  }
}

/** Memory-only return navigation, owned by the exact local session. No protected result is cached. */
@Injectable({ providedIn: 'root' })
export class PortfolioNavigation {
  private readonly session = inject(SessionService);
  private owner = '';
  private saved: PortfolioLocation | null = null;
  private key(): string {
    const s = this.session.current();
    return s?.staff ? `${s.firmId}:${s.userId}:${s.generation}:${this.session.invalidation()}` : '';
  }
  read(): PortfolioLocation | null {
    if (!this.key() || this.owner !== this.key()) this.forget();
    return this.saved;
  }
  forget(): void { this.saved = null; this.owner = ''; }
  remember(location: PortfolioLocation): void { this.owner = this.key(); this.saved = this.owner ? { ...location } : null; }
  label(): string {
    const view = this.read()?.view;
    return view === 'progress' ? 'Client progress tracker' : view === 'renewals' ? 'Annual renewals' :
      view === 'deadlines' ? 'Deadlines and exceptions' : 'Portfolio';
  }
  params(): Record<string, string | number | null> {
    const location = this.read();
    if (location?.view === 'progress') return { ...location };
    if (location?.view === 'renewals') return { view: location.view, search: location.search, status: location.status, page: location.page };
    if (location?.view === 'deadlines') return { view: location.view, mode: location.mode, timing: location.timing,
      days: location.days, page: location.page };
    return { search: location?.search ?? '', page: location?.page ?? 0, pageSize: location?.pageSize ?? 25,
      selected: location?.selected ?? null };
  }
}
