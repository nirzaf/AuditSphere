import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, Router, provideRouter } from '@angular/router';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { BehaviorSubject } from 'rxjs';
import { AnnualRenewals } from './annual-renewals';
import { ClientProgressTracker } from './client-progress';
import { Portfolio } from './portfolio';
import { DeadlineCentre, decodeDeadlineCalendar } from './deadline-centre';
import { PortfolioNavigation, decodeAnnualRenewals, decodeClientProgress, decodeClientProgressEngagements, decodePortfolioWorkspace, portfolioLocation, portfolioWindow } from './portfolio-contracts';
import { SessionService } from '../../core/session';
import { WorkspaceAvailability } from '../../core/workspace-availability';
import { Api, CommandOutcome } from '../../core/api';
const id = '11111111-1111-4111-8111-111111111111';
const payload = {
  search: '', clients: { items: [{ id, name: 'Scoped client', engagements: 1, isArchived: true }], total: 1, page: 0, pageSize: 25 },
  metrics: { clients: 1, engagements: 1, openHolds: 1, pendingOperations: 1, readyCandidates: 1, issuedReleases: 0 },
  hasActiveMicrosoftConfiguration: false, recentLimit: 25, candidateTotal: 1, packageTotal: 0,
  candidates: [{ id, clientId: id, engagementId: id, clientName: 'Scoped client', targetKind: 'WORKPAPER', targetRevision: '9007199254740993', status: 'READY', createdAt: '2026-10-01T12:00:00Z' }], packages: [],
};
const renewal = {
  search: '', status: 'all', page: 0, pageSize: 25, total: 1, asOfDate: '2026-12-02', throughDate: '2027-03-02',
  canReadPriorFees: true, counts: { overdue: 1, dueToday: 0, upcoming: 0, exists: 0, overlap: 0 },
  items: [{ clientId: id, clientName: 'Synthetic renewal client', sourceEngagementId: id, serviceRoute: 'AccountingOnly',
    sourcePeriodStart: '2025-12-01', sourcePeriodEnd: '2026-11-30', nextPeriodStart: '2026-12-01', nextPeriodEnd: '2027-11-30',
    status: 'OVERDUE', priorFee: { amount: '10000.1250', currency: 'QAR' } }],
};

describe('Portfolio workspace and navigation contracts', () => {
  it('pages only the authorized recent window and clamps a stale page after filtering', () => {
    const rows = Array.from({ length: 25 }, (_, i) => i);
    expect(portfolioWindow(rows, 2, 10).items).toEqual([20,21,22,23,24]);
    expect(portfolioWindow(rows.slice(0, 3), 2, 10).page).toBe(0);
    expect(portfolioWindow(rows, 0, 25).items).toHaveLength(25);
    expect(() => portfolioWindow([...rows, 26], 0, 10)).toThrow();
    expect(() => portfolioWindow(rows, 0, 100)).toThrow();
  });
  it('preserves exact revisions and rejects invalid or unbounded projections', () => {
    expect(decodePortfolioWorkspace(payload).candidates[0].targetRevision).toBe('9007199254740993');
    expect(() => decodePortfolioWorkspace({ ...payload, recentLimit: 1000 })).toThrow();
    expect(() => decodePortfolioWorkspace({ ...payload, candidates: Array(26).fill(payload.candidates[0]) })).toThrow();
    expect(() => decodePortfolioWorkspace({ ...payload, metrics: { ...payload.metrics, clients: 0 } })).toThrow();
    expect(() => decodePortfolioWorkspace({ ...payload, candidates: [{ ...payload.candidates[0], targetRevision: 9007199254740992 }] })).toThrow();
  });
  it('bounds URL filters, pages and selected identities', () => {
    expect(portfolioLocation(k => ({ search: '  Name ', page: '2', selected: id } as Record<string,string>)[k] ?? null)).toEqual({ search: 'Name', page: 2, pageSize: 25, selected: id });
    for (const values of [{ page: '-1' }, { page: '10001' }, { page: '01' }, { selected: 'email@test' }, { search: 'a'.repeat(101) }])
      expect(portfolioLocation(k => (values as Record<string,string | undefined>)[k] ?? null)).toBeNull();
  });
  it('binds the deadline calendar to the requested window and refuses duplicates or nonmatching dates', () => {
    const q = { view: 'deadlines', timing: 'overdue', days: '7' } as Record<string, string>;
    const location = portfolioLocation(k => q[k] ?? null);
    if (location?.view !== 'deadlines') throw new Error('Missing deadline location');
    const item = { sourceId: id, engagementId: id, clientId: id, clientName: 'Synthetic client', serviceRoute: 'AccountingOnly',
      periodStart: '2025-01-01', periodEnd: '2025-12-31', kind: 'STATUTORY_CUTOFF', title: 'Recorded statutory cutoff',
      date: '2026-12-01', staffName: 'Synthetic scheduler' };
    const response = { page: 0, days: 7, asOfDateUtc: '2026-12-02', throughDateUtc: '2026-12-09', timing: 'overdue',
      hasMore: false, items: [item] };
    expect(decodeDeadlineCalendar(response, location).items[0].date).toBe(item.date);
    expect(() => decodeDeadlineCalendar({ ...response, page: 1 }, location)).toThrow();
    expect(() => decodeDeadlineCalendar({ ...response, items: [item, item] }, location)).toThrow();
    expect(() => decodeDeadlineCalendar({ ...response, items: [{ ...item, date: '2026-12-02' }] }, location)).toThrow();
    expect(portfolioLocation(k => ({ ...q, days: '9' } as Record<string, string>)[k] ?? null)).toBeNull();
  });
  it('bounds annual renewal location and refuses an invalid fee or response basis', () => {
    const location = portfolioLocation(k => k === 'view' ? 'renewals' : null);
    if (location?.view !== 'renewals') throw new Error('Missing renewal location');
    expect(decodeAnnualRenewals(renewal, location).items[0].priorFee?.amount).toBe('10000.1250');
    expect(() => decodeAnnualRenewals({ ...renewal, canReadPriorFees: false }, location)).toThrow();
    expect(() => decodeAnnualRenewals({ ...renewal, page: 1 }, location)).toThrow();
    expect(portfolioLocation(k => ({ view: 'renewals', status: 'ready' })[k as 'view' | 'status'] ?? null)).toBeNull();
  });

  it('keeps focus on the annual renewal results when moving to the next page', () => {
    const location = portfolioLocation(key => key === 'view' ? 'renewals' : null);
    if (location?.view !== 'renewals') throw new Error('Missing renewal location');
    TestBed.configureTestingModule({ imports: [AnnualRenewals],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });
    TestBed.inject(SessionService).current.set({ userId: id, firmId: id, generation: '1', staff: true });
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const fixture = TestBed.createComponent(AnnualRenewals);
    fixture.componentRef.setInput('location', location);
    TestBed.tick();
    TestBed.inject(HttpTestingController).expectOne('/api/ui/portfolio/renewals?search=&status=all&page=0')
      .flush({ ...renewal, total: 26, counts: { ...renewal.counts, overdue: 26 },
        items: Array.from({ length: 25 }, (_, index) => {
          const key = `11111111-1111-4111-8111-${String(index + 1).padStart(12, '0')}`;
          return { ...renewal.items[0], clientId: key, sourceEngagementId: key };
        }),
      });
    TestBed.tick();
    const root = fixture.nativeElement as HTMLElement;
    const next = root.querySelector<HTMLButtonElement>('nav[aria-label="Renewal pages"] button')!;
    expect(next.textContent?.trim()).toBe('Next');
    next.focus();
    next.click();
    expect(navigate).toHaveBeenCalledWith(['/app'], { queryParams: { view: 'renewals', search: null, status: null, page: 1 } });
    expect(document.activeElement).toBe(root.querySelector('#renewal-results'));
  });

  it('keeps focus inside the deadline calendar while a different page loads', () => {
    const location = portfolioLocation(key => key === 'view' ? 'deadlines' : key === 'page' ? '1' : null);
    if (location?.view !== 'deadlines') throw new Error('Missing deadline location');
    TestBed.configureTestingModule({ imports: [DeadlineCentre],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });
    TestBed.inject(SessionService).current.set({ userId: id, firmId: id, generation: '1', staff: true });
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const fixture = TestBed.createComponent(DeadlineCentre);
    const http = TestBed.inject(HttpTestingController);
    fixture.componentRef.setInput('location', location);
    TestBed.tick();
    http.expectOne(request => request.url.startsWith('/api/ui/portfolio/deadlines?')).flush({
      page: 1, days: 30, asOfDateUtc: '2026-12-02', throughDateUtc: '2027-01-01', timing: 'all',
      hasMore: false, items: [],
    });
    TestBed.tick();
    const root = fixture.nativeElement as HTMLElement;
    const previous = root.querySelector<HTMLButtonElement>('nav[aria-label="Deadline calendar pages"] button')!;
    previous.focus();
    previous.click();
    expect(navigate).toHaveBeenCalledWith(['/app'], { queryParams: { view: 'deadlines', days: '30', timing: 'all', page: null } });
    expect(document.activeElement).toBe(root.querySelector('#calendar-title'));
  });
});

describe('Native portfolio reads and export fences', () => {
  let params: BehaviorSubject<ReturnType<typeof convertToParamMap>>;
  beforeEach(() => {
    params = new BehaviorSubject(convertToParamMap({}));
    TestBed.configureTestingModule({ imports: [Portfolio], providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting(),
      { provide: ActivatedRoute, useValue: { queryParamMap: params, snapshot: { queryParamMap: params.value } } }] });
    TestBed.inject(SessionService).current.set({ userId: id, firmId: id, generation: '1', staff: true });
  });
  afterEach(() => {
    const http = TestBed.inject(HttpTestingController);
    // The progress panel loads its own projection (covered by engagement-progress.spec); this spec owns the workspace read.
    for (const panel of http.match(r => r.url.startsWith('/api/ui/portfolio/progress'))) expect(panel.request.method).toBe('GET');
    http.verify({ ignoreCancelled: true });
    TestBed.resetTestingModule();
  });
  function open() {
    const f = TestBed.createComponent(Portfolio); f.detectChanges(); TestBed.tick();
    TestBed.inject(HttpTestingController).expectOne('/api/ui/workspace-availability').flush({
      userId: id, firmId: id, generation: '1', staff: true, destinations: [],
      tasks: 'available', reviews: 'available', templates: 'available', validForMs: 30000,
    });
    TestBed.tick();
    return f;
  }
  function read() { return TestBed.inject(HttpTestingController).expectOne(r => r.url.startsWith('/api/ui/portfolio/workspace?')); }
  it('loads only renewals, preserves the reviewed source link and clears rows when scope is denied', () => {
    params.next(convertToParamMap({ view: 'renewals' }));
    const f = open(), http = TestBed.inject(HttpTestingController);
    http.expectNone(r => r.url.startsWith('/api/ui/portfolio/workspace') || r.url.startsWith('/api/ui/portfolio/progress'));
    http.expectOne('/api/ui/portfolio/renewals?search=&status=all&page=0').flush(renewal); TestBed.tick();
    expect(f.nativeElement.querySelector('form[aria-label="Annual renewal filters"]')).not.toBeNull();
    const prepare = f.nativeElement.querySelector('tbody a');
    expect(prepare.getAttribute('href')).toBe(`/app/clients/${id}/engagements/new?annualSourceEngagementId=${id}`);
    expect(f.nativeElement.textContent).toContain('QAR 10,000.125');
    params.next(convertToParamMap({ view: 'renewals', status: 'EXISTS' })); TestBed.tick();
    http.expectOne('/api/ui/portfolio/renewals?search=&status=EXISTS&page=0').flush({}, { status: 403, statusText: 'Forbidden' });
    TestBed.tick();
    expect(f.nativeElement.textContent).not.toContain('Synthetic renewal client');
    expect(f.nativeElement.querySelector('tbody a')).toBeNull();
    const root = f.nativeElement as HTMLElement;
    expect(root.querySelector('.renewal-access-denied')?.getAttribute('role')).toBe('status');
    expect(root.querySelector('.renewal-access-denied')?.textContent).toContain('engagement preparation access');
    expect(root.querySelector('form[aria-label="Annual renewal filters"]')).toBeNull();
    expect(Array.from(root.querySelectorAll('button')).some(button => button.textContent?.trim() === 'Retry renewals')).toBe(false);

    params.next(convertToParamMap({ view: 'renewals', status: 'UPCOMING' })); TestBed.tick();
    const upcomingUrl = '/api/ui/portfolio/renewals?search=&status=UPCOMING&page=0';
    http.expectOne(upcomingUrl).flush({}, { status: 503, statusText: 'Unavailable' }); TestBed.tick();
    expect(root.querySelector('[role="alert"]')?.textContent).toContain('Temporarily unavailable');
    expect(root.querySelector('form[aria-label="Annual renewal filters"]')).not.toBeNull();
    const retry = Array.from(root.querySelectorAll('button')).find(button => button.textContent?.trim() === 'Retry renewals');
    expect(retry).toBeTruthy();
    retry!.click(); TestBed.tick();
    http.expectOne(upcomingUrl).flush({ ...renewal, status: 'UPCOMING', counts: { ...renewal.counts, overdue: 0, upcoming: 1 },
      items: [{ ...renewal.items[0], status: 'UPCOMING', nextPeriodStart: '2026-12-03', nextPeriodEnd: '2027-12-02' }] }); TestBed.tick();
    expect(root.textContent).toContain('Synthetic renewal client');
  });
  it('renders scoped summary and panels without fabricating external verification', () => {
    const f = open(); read().flush(payload); TestBed.tick();
    const text = f.nativeElement.textContent;
    expect(text).toContain('Open holds'); expect(text).toContain('9007199254740993');
    expect(text).toContain('Archived');
    expect(text).toContain('No active Microsoft 365 configuration'); expect(text).toContain('No financial packages');
    expect(f.nativeElement.querySelectorAll('.portfolio-clients tbody tr').length).toBe(1);
  });
  it('cancels old reads and refuses mismatched search/page responses', () => {
    const f = open(), old = read(); params.next(convertToParamMap({ search: 'NEXT', page: '1' })); TestBed.tick();
    expect(old.cancelled).toBe(true); read().flush(payload); TestBed.tick();
    expect(f.componentInstance.view.data()).toBeNull(); expect(f.componentInstance.view.error()).toContain('Unsupported response');
  });
  it('removes protected content and the typed filter when the session ends', () => {
    params.next(convertToParamMap({ search: 'private' })); const f = open();
    read().flush({ ...payload, search: 'private' }); TestBed.tick();
    const session = TestBed.inject(SessionService); session.clear(); TestBed.tick();
    expect(f.componentInstance.view.data()).toBeNull(); expect(f.componentInstance.model().search).toBe('');
    expect(f.nativeElement.textContent).not.toContain('Scoped client');
  });
  it('retains only location under the exact identity and epoch, never portfolio data', () => {
    const navigation = TestBed.inject(PortfolioNavigation); navigation.remember({ search: 'client', page: 2, pageSize: 25, selected: id });
    expect(navigation.params()).toEqual({ search: 'client', page: 2, pageSize: 25, selected: id });
    TestBed.inject(SessionService).invalidation.update(n => n + 1);
    expect(navigation.read()).toBeNull();
    navigation.remember({ search: 'new', page: 0, pageSize: 25, selected: null });
    TestBed.inject(SessionService).current.update(s => s && ({ ...s, userId: '22222222-2222-4222-8222-222222222222' }));
    expect(navigation.read()).toBeNull();
  });
  it('supports only reviewed client page sizes without losing the search', () => {
    params.next(convertToParamMap({ search: 'client', pageSize: '10' }));
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const f = open(); read().flush({ ...payload, search: 'client', clients: { ...payload.clients, pageSize: 10 } }); TestBed.tick();
    expect(f.componentInstance.view.data()?.clients.pageSize).toBe(10);
    f.componentInstance.resizePage('25');
    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: { search: 'client', page: 0, pageSize: 25 } }));
    expect(f.componentInstance.createdAt('bad')).toBe('Unsupported timestamp');
  });
  it('keeps candidate and package pagers separate and includes no hidden records', () => {
    const f = open(); read().flush({ ...payload, candidateTotal: 25, candidates: Array.from({ length: 25 }, (_, i) =>
      ({ ...payload.candidates[0], id: `11111111-1111-4111-8111-${String(i + 1).padStart(12,'0')}` })) }); TestBed.tick();
    expect(f.componentInstance.candidates().items).toHaveLength(10);
    f.componentInstance.recentPage('candidate', 2); expect(f.componentInstance.candidates().items).toHaveLength(5);
    expect(f.componentInstance.packages().page).toBe(0);
    f.componentInstance.recentSize('candidate', '25'); expect(f.componentInstance.candidates().items).toHaveLength(25);
    f.componentInstance.recentPage('candidate', 100); expect(f.componentInstance.candidates().page).toBe(0);
  });
  it('restores an explicit client-list return without reusing protected results', async () => {
    TestBed.inject(PortfolioNavigation).remember({ search: 'restored', page: 2, pageSize: 25, selected: id });
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    open(); read().flush(payload); TestBed.tick();
    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: { search: 'restored', page: 2, pageSize: 25, selected: id }, replaceUrl: true }));
  });
  it('fences a late export after filter change or component destruction', async () => {
    const f = open(); read().flush(payload); TestBed.tick();
    let finish!: (v: CommandOutcome<{ fileName: string; headers: Record<string,string> }>) => void;
    let accept!: (metadata: { fileName: string; headers: Record<string,string>; byteCount: number; contentType: string }) => boolean;
    vi.spyOn(TestBed.inject(Api), 'download').mockImplementation((_url, _body, callback) => {
      accept = callback!; return new Promise(resolve => { finish = resolve; });
    });
    const pending = f.componentInstance.download();
    const metadata = { fileName: 'auditsphere-portfolio.csv', headers: {}, byteCount: 100, contentType: 'text/csv; charset=utf-8' };
    expect(accept(metadata)).toBe(true); expect(accept({ ...metadata, fileName: 'unexpected.html' })).toBe(false);
    params.next(convertToParamMap({ search: 'changed' })); TestBed.tick(); read().flush({ ...payload, search: 'changed' }); TestBed.tick();
    expect(accept(metadata)).toBe(false); f.destroy();
    finish({ ok: true, value: { fileName: metadata.fileName, headers: {} } }); await pending;
    expect(f.componentInstance.message()).toBe('');
  });
  it('does not save or report an export after availability is invalidated', async () => {
    const f = open(); read().flush(payload); TestBed.tick();
    let finish!: (v: CommandOutcome<{ fileName: string; headers: Record<string,string> }>) => void;
    let accept!: (metadata: { fileName: string; headers: Record<string,string>; byteCount: number; contentType: string }) => boolean;
    vi.spyOn(TestBed.inject(Api), 'download').mockImplementation((_url, _body, callback) => {
      accept = callback!; return new Promise(resolve => { finish = resolve; });
    });
    const pending = f.componentInstance.download();
    const metadata = { fileName: 'auditsphere-portfolio.csv', headers: {}, byteCount: 100, contentType: 'text/csv' };
    expect(accept(metadata)).toBe(true);
    TestBed.inject(WorkspaceAvailability).invalidate();
    expect(accept(metadata)).toBe(false);
    finish({ ok: true, value: { fileName: metadata.fileName, headers: {} } }); await pending;
    expect(f.componentInstance.message()).toBe('');
    expect(f.componentInstance.exporting()).toBe(false);
  });
  it('shows the client-limit refusal and lets the user retry after narrowing the search', async () => {
    const f = open(); read().flush(payload); TestBed.tick();
    const api = TestBed.inject(Api);
    const download = vi.spyOn(api, 'download')
      .mockResolvedValueOnce({ ok: false, unknown: false, code: 'download.refused', status: 400,
        message: 'Narrow the search before exporting. The client export limit was exceeded.' })
      .mockResolvedValueOnce({ ok: true, value: { fileName: 'auditsphere-portfolio.csv', headers: {} } });

    await f.componentInstance.download(); TestBed.tick();
    expect(f.componentInstance.failed()).toBe(true);
    expect(f.componentInstance.exporting()).toBe(false);
    expect(f.nativeElement.textContent).toContain('Narrow the search before exporting. The client export limit was exceeded.');
    const exportButton = Array.from(f.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>)
      .find((button) => button.textContent?.includes('Download scoped CSV'))!;
    expect(exportButton.disabled).toBe(false);

    params.next(convertToParamMap({ search: 'client' })); TestBed.tick();
    read().flush({ ...payload, search: 'client' }); TestBed.tick();
    await f.componentInstance.download(); TestBed.tick();
    expect(download).toHaveBeenCalledTimes(2);
    expect(download).toHaveBeenNthCalledWith(2, '/api/ui/portfolio/export', { search: 'client' }, expect.any(Function));
    expect(f.componentInstance.failed()).toBe(false);
    expect(f.nativeElement.textContent).toContain('Scoped CSV downloaded. The recent-record window is included; this export is not release approval.');
    expect(f.nativeElement.textContent).not.toContain('client export limit was exceeded');
  });
});

describe('client progress read contract', () => {
  const clientId = '11111111-1111-4111-8111-111111111111';
  const engagementId = '22222222-2222-4222-8222-222222222222';
  const foreignId = '33333333-3333-4333-8333-333333333333';
  const utc = '2026-12-01T12:00:00+00:00';
  const values = { view: 'progress', selected: clientId, periodFrom: '2026-10-01' } as Record<string, string>;
  const location = portfolioLocation(key => values[key] ?? null);
  if (location?.view !== 'progress') throw new Error('Expected a tracker location');
  const filter = { search: '', clientState: 'current', service: null, periodFrom: '2026-10-01', periodTo: null };
  const preview = {
    engagementId, clientId, clientName: 'Synthetic', serviceRoute: 'FinancialStatementAudit',
    periodStart: '2026-01-01', periodEnd: '2026-12-31', lifecycleRoute: true, phase: 'Manager review',
    stageLabel: 'Managerial review', stageIndex: 7, canonicalStage: 'MANAGERIAL_REVIEW', evaluationComplete: true,
    percentComplete: 99, applicableRequired: 10, completedRequired: 10, pendingRequired: 0, blockedRequired: 0,
    notApplicable: 0, optionalApplicable: 4, optionalCompleted: 3, gateOpen: true, gates: ['Review remains open'],
    nextAction: 'Review engagement', nextActionLink: '/app/engagements/' + engagementId, steps: [], evaluatedAtUtc: utc,
  };
  const row = { clientId, clientName: 'Synthetic', isArchived: false, visibleEngagementCount: 1,
    canOpenClient: false, engagementPreview: [preview], hasMoreEngagements: false };
  const page = { filter, page: 0, pageSize: 10, totalClients: 1, totalVisibleEngagements: 1,
    zeroVisibleEngagementClients: null, evaluatedAtUtc: utc, serviceOptions: ['FinancialStatementAudit'], items: [row] };

  it('keeps the stage distinct from task completion and accepts a matching detail page', () => {
    expect(decodeClientProgress(page, location).items[0].engagementPreview[0]).toMatchObject({
      stageIndex: 7, percentComplete: 99, gateOpen: true,
    });
    expect(decodeClientProgressEngagements({
      clientId, filter, page: 0, pageSize: 10, totalVisibleEngagements: 1, evaluatedAtUtc: utc, items: [preview],
    }, location).clientId).toBe(clientId);
  });

  it('rejects mismatched filters, dates, totals, foreign and duplicate identities, and unsafe links', () => {
    expect(portfolioLocation(key => ({ ...values, periodFrom: '2026-02-30' } as Record<string, string>)[key] ?? null)).toBeNull();
    expect(portfolioLocation(key => ({ ...values, pageSize: '25' } as Record<string, string>)[key] ?? null)).toBeNull();
    for (const bad of [
      { ...page, filter: { ...filter, periodFrom: '2026-11-01' } },
      { ...page, totalVisibleEngagements: 0 },
      { ...page, items: [{ ...row, hasMoreEngagements: true }] },
      { ...page, totalClients: 2, totalVisibleEngagements: 2, items: [row, row] },
      { ...page, items: [{ ...row, engagementPreview: [{ ...preview, clientId: foreignId }] }] },
      { ...page, items: [{ ...row, engagementPreview: [{ ...preview, canonicalStage: 'PARTNER_APPROVAL' }] }] },
      { ...page, items: [{ ...row, engagementPreview: [{ ...preview, nextActionLink: '/app/../portal' }] }] },
    ]) {
      expect(() => decodeClientProgress(bad, location)).toThrow();
    }
  });

  it('keeps focus in the tracker while another client page loads', () => {
    TestBed.configureTestingModule({ imports: [ClientProgressTracker],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });
    TestBed.inject(SessionService).current.set({ userId: id, firmId: id, generation: '1', staff: true });
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const fixture = TestBed.createComponent(ClientProgressTracker);
    const http = TestBed.inject(HttpTestingController);
    const list = (index: number) => http.expectOne(request => request.url.startsWith('/api/ui/portfolio/client-progress?') &&
      new URLSearchParams(request.url.split('?')[1]).get('page') === String(index));
    const firstPage = { ...location, selected: null };
    fixture.componentRef.setInput('location', { ...firstPage, page: 1 });
    TestBed.tick();
    list(1).flush({ ...page, page: 1, totalClients: 11 });
    TestBed.tick();

    const root = fixture.nativeElement as HTMLElement;
    const previous = root.querySelector<HTMLButtonElement>('nav[aria-label="Client progress pages"] button')!;
    expect(previous.textContent?.trim()).toBe('Previous clients');
    previous.focus();
    previous.click();
    expect(navigate).toHaveBeenCalled();
    fixture.componentRef.setInput('location', firstPage);
    TestBed.tick();
    expect(root.contains(previous)).toBe(false);
    expect(document.activeElement).toBe(root.querySelector('#client-progress-results'));
    list(0).flush(page);
    TestBed.tick();
    expect(document.activeElement).toBe(root.querySelector('#client-progress-results'));
  });

  it('fences refreshed results and only links to currently available task destinations', () => {
    const visibility = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('visible');
    const params = new BehaviorSubject(convertToParamMap({ view: 'progress', search: 'Synthetic' }));
    TestBed.configureTestingModule({ imports: [Portfolio], providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting(),
      { provide: ActivatedRoute, useValue: { queryParamMap: params, snapshot: { queryParamMap: params.value } } }] });
    try {
      TestBed.inject(SessionService).current.set({ userId: id, firmId: id, generation: '1', staff: true });
      const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
      const fixture = TestBed.createComponent(Portfolio);
      const http = TestBed.inject(HttpTestingController);
      const availability = { userId: id, firmId: id, generation: '1', staff: true, destinations: ['portfolio'],
        tasks: 'not_enabled', reviews: 'available', templates: 'available', validForMs: 30000 };
      const list = () => http.expectOne(request => request.url.startsWith('/api/ui/portfolio/client-progress?'));
      const text = () => (fixture.nativeElement as HTMLElement).textContent;
      TestBed.tick();
      http.expectOne('/api/ui/workspace-availability').flush(availability);
      TestBed.tick();
      const result = { ...page, filter: { ...filter, search: 'Synthetic', periodFrom: null }, zeroVisibleEngagementClients: 0,
        items: [{ ...row, engagementPreview: [{ ...preview, nextAction: 'Review tests',
          nextActionLink: '/app/work?engagementId=' + engagementId }] }] };
      list().flush(result);
      TestBed.tick();
      expect(text()).toContain('Review tests');
      const root = fixture.nativeElement as HTMLElement;
      const detailPanel = root.querySelector<HTMLElement>('#client-progress-' + clientId)!;
      expect(root.querySelector('[aria-controls="client-progress-' + clientId + '"]')?.getAttribute('aria-expanded')).toBe('false');
      expect(detailPanel.hidden).toBe(true);
      expect(detailPanel.textContent).not.toContain('Review tests');
      expect((fixture.nativeElement as HTMLElement).querySelector('audit-client-progress-tracker a[href^="/app/work"]')).toBeNull();
      http.expectNone(request => request.url.startsWith('/api/ui/portfolio/workspace') ||
        request.url.startsWith('/api/ui/portfolio/client-progress/'));

      // The independent detail snapshot can be empty even while the list still has a preview.
      params.next(convertToParamMap({ view: 'progress', search: 'Synthetic', selected: clientId, engagementPage: '1' }));
      TestBed.tick();
      http.expectOne(request => request.url.startsWith('/api/ui/portfolio/client-progress/' + clientId + '/engagements?'))
        .flush({ clientId, filter: result.filter, page: 1, pageSize: 10, totalVisibleEngagements: 0,
          evaluatedAtUtc: utc, items: [] });
      TestBed.tick();
      expect(text()).toContain('No engagements match these filters in your current scope.');
      expect(detailPanel.hidden).toBe(false);
      expect(detailPanel.textContent).toContain('No engagements match these filters in your current scope.');
      expect((fixture.nativeElement as HTMLElement).querySelectorAll('#client-progress-results')).toHaveLength(1);
      const buttons = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('button'));
      const previous = buttons.find(element => element.textContent?.trim() === 'Previous engagements')!;
      previous.focus();
      previous.click();
      expect(document.activeElement).toBe(buttons.find(element => element.textContent?.trim() === 'Close engagements'));
      params.next(convertToParamMap({ view: 'progress', search: 'Synthetic' }));
      TestBed.tick();

      const button = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('button'))
        .find(element => element.textContent?.trim() === 'View matching engagements')!;
      button.focus();
      window.dispatchEvent(new Event('focus'));
      const refreshing = list();
      http.expectOne('/api/ui/workspace-availability').flush(availability);
      TestBed.tick();
      expect(text()).toContain('Refreshing');
      expect(document.activeElement).toBe(button);

      visibility.mockReturnValue('hidden');
      document.dispatchEvent(new Event('visibilitychange'));
      TestBed.tick();
      expect(refreshing.cancelled).toBe(true);
      window.dispatchEvent(new Event('focus'));
      http.expectNone(request => request.url.startsWith('/api/ui/portfolio/client-progress'));

      visibility.mockReturnValue('visible');
      document.dispatchEvent(new Event('visibilitychange'));
      TestBed.tick();
      const returning = list();
      http.expectOne('/api/ui/workspace-availability').flush(availability);
      params.next(convertToParamMap({ view: 'progress', search: 'Changed', selected: clientId }));
      TestBed.tick();
      expect(returning.cancelled).toBe(true);
      expect(text()).not.toContain('Review tests');
      list().flush({ ...result, filter: { ...result.filter, search: 'Changed' }, totalClients: 0,
        totalVisibleEngagements: 0, items: [] });
      TestBed.tick();
      expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({
        queryParams: { selected: null, engagementPage: null }, replaceUrl: true,
      }));
      http.expectNone(request => request.url.startsWith('/api/ui/portfolio/client-progress/'));
      params.next(convertToParamMap({ view: 'progress', search: 'Denied' }));
      TestBed.tick();
      list().flush({}, { status: 403, statusText: 'Forbidden' });
      TestBed.tick();
      expect(text()).not.toContain('Matching clients');
      expect(TestBed.inject(PortfolioNavigation).read()).toBeNull();
      expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: { view: 'progress' }, replaceUrl: true }));
      http.verify({ ignoreCancelled: true });
    } finally {
      visibility.mockRestore();
      TestBed.resetTestingModule();
    }
  });
});
