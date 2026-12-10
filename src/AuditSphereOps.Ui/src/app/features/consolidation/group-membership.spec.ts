import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { SessionService } from '../../core/session';
import { ConsolidationGroupMembership, percentagePoints } from './group-membership';

const groupId = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';
const otherGroupId = '11111111-1111-4111-8111-111111111111';
const clientId = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb';
const actorId = 'cccccccc-cccc-4ccc-8ccc-cccccccccccc';
const firmId = 'dddddddd-dddd-4ddd-8ddd-dddddddddddd';
const baseUrl = `/api/ui/consolidation/groups/${groupId}/members`;

function workspace(members: object[] = [], revision = 3) {
  return { groupId, groupCode: 'HOLDCO-01', groupName: 'Holding Company Group', groupRevision: revision,
    page: 0, pageSize: 25, total: members.length, members,
    eligibleClients: [{ id: clientId, legalName: 'Synthetic Legal Entity' }], canAddMember: true };
}

function member(overrides: Record<string, unknown> = {}) {
  return { id: 'eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee', clientId, clientName: 'Synthetic Legal Entity',
    effectiveFrom: '2026-01-01', effectiveTo: null, controlMethod: 'CONTROLLED', ownershipPercent: '91.123456',
    economicInterestPercent: '78.654321', evidenceReference: 'PERIMETER-APPROVAL-01', status: 'APPROVED', revision: 1,
    ...overrides };
}

function fillMembership(component: ConsolidationGroupMembership) {
  Object.assign(component.draft(), {
    clientId, effectiveFrom: '2026-01-01', effectiveTo: '', controlMethod: 'CONTROLLED',
    ownershipPercent: '91.123456', economicInterestPercent: '78.654321', evidenceReference: 'PERIMETER-APPROVAL-01',
  });
}

describe('consolidation group membership', () => {
  let http: HttpTestingController;

  beforeEach(() => {
    sessionStorage.clear();
    TestBed.configureTestingModule({
      imports: [ConsolidationGroupMembership],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    TestBed.inject(SessionService).current.set({ userId: actorId, firmId, generation: '1', staff: true });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    try { http.verify({ ignoreCancelled: true }); }
    finally { TestBed.resetTestingModule(); sessionStorage.clear(); vi.restoreAllMocks(); }
  });

  it('accepts exact percentage points from 0 through 100 and rejects out-of-range or over-precision input', () => {
    expect(percentagePoints('0')).toBe('0');
    expect(percentagePoints('100')).toBe('100');
    expect(percentagePoints('91.123456')).toBe('91.123456');
    expect(percentagePoints('100.000001')).toBeNull();
    expect(percentagePoints('-0.000001')).toBeNull();
    expect(percentagePoints('91.1234567')).toBeNull();
    expect(percentagePoints('1e2')).toBeNull();
  });

  async function open() {
    const fixture = TestBed.createComponent(ConsolidationGroupMembership);
    fixture.componentRef.setInput('groupId', groupId);
    fixture.detectChanges();
    http.expectOne(`${baseUrl}?page=0&pageSize=25`).flush(workspace());
    await fixture.whenStable();
    fixture.detectChanges();
    return { fixture, component: fixture.componentInstance };
  }

  it('keeps keyboard focus on the membership heading while a page read replaces the list', async () => {
    const fixture = TestBed.createComponent(ConsolidationGroupMembership);
    fixture.componentRef.setInput('groupId', groupId);
    fixture.detectChanges();
    http.expectOne(`${baseUrl}?page=0&pageSize=25`).flush({ ...workspace([member()]), total: 26 });
    await fixture.whenStable();
    fixture.detectChanges();

    const host = fixture.nativeElement as HTMLElement;
    const heading = host.querySelector('#membership-heading');
    const next = host.querySelector<HTMLButtonElement>('[aria-label="Group membership history pages"] button:last-child')!;
    next.focus();
    next.click();
    fixture.detectChanges();
    const nextPage = http.expectOne(`${baseUrl}?page=1&pageSize=25`);
    const focusDuringLoad = document.activeElement;
    nextPage.flush({ ...workspace([member({ id: 'ffffffff-ffff-4fff-8fff-ffffffffffff' })]), page: 1, total: 26 });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(host.querySelector('#membership-heading')).toBe(heading);
    expect(focusDuringLoad).toBe(heading);
    expect(document.activeElement).toBe(heading);
    expect(host.textContent).toContain('Page 2 of 2');
    fixture.destroy();
  });

  it('explains Administrator oversight while hiding membership changes and refusing a direct UI submission', async () => {
    const fixture = TestBed.createComponent(ConsolidationGroupMembership);
    fixture.componentRef.setInput('groupId', groupId);
    fixture.detectChanges();
    http.expectOne(`${baseUrl}?page=0&pageSize=25`).flush({ ...workspace([member()]),
      accessMode: 'READ_ONLY', accessReason: 'Synthetic group oversight reason', canAddMember: false, eligibleClients: [] });
    await fixture.whenStable(); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Read-only — Synthetic group oversight reason');
    expect(fixture.nativeElement.textContent).toContain('Synthetic Legal Entity');
    expect(fixture.nativeElement.querySelector('form')).toBeNull();
    await fixture.componentInstance.addMember();
    http.expectNone({ method: 'POST', url: baseUrl });
  });

  it('posts the exact decimal strings once and reloads the retained perimeter after success', async () => {
    const { fixture, component } = await open();
    fillMembership(component);
    component.draft().controlMethod = ' controlled ';
    component.draft().evidenceReference = ' PERIMETER-APPROVAL-01 ';

    const adding = component.addMember();
    const request = http.expectOne({ method: 'POST', url: baseUrl });
    expect(request.request.body).toEqual({ clientId, effectiveFrom: '2026-01-01', effectiveTo: null,
      controlMethod: 'controlled', ownershipPercent: '91.123456', economicInterestPercent: '78.654321',
      evidenceReference: 'PERIMETER-APPROVAL-01' });
    request.flush({ value: null });
    await adding;

    http.expectOne(`${baseUrl}?page=0&pageSize=25`).flush(workspace([member()], 4));
    await fixture.whenStable();
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('Group revision 4');
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('91.123456%');
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('78.654321%');
  });

  it('reconciles an uncertain submission from the exact scoped membership and never resends it', async () => {
    const { component } = await open();
    fillMembership(component);

    const adding = component.addMember();
    http.expectOne({ method: 'POST', url: baseUrl }).flush({}, { status: 503, statusText: 'Unavailable' });
    await adding;
    expect(component.submission().command.uncertain()).toBe(true);

    const recovering = component.recoverMembership();
    const lookupUrl = `${baseUrl}?page=0&pageSize=25&clientId=${clientId}&effectiveFrom=2026-01-01`;
    http.expectOne({ method: 'GET', url: lookupUrl }).flush(workspace([member()]));
    await recovering;
    http.expectOne(`${baseUrl}?page=0&pageSize=25`).flush(workspace([member()], 4));
    expect(component.submission().command.uncertain()).toBe(false);
    expect(component.submission().pending()).toBeNull();
    http.expectNone({ method: 'POST', url: baseUrl });
  });

  it('checks the original group after a switch and refuses a matching row from another group', async () => {
    const { fixture, component } = await open();
    fillMembership(component);
    const adding = component.addMember();
    http.expectOne({ method: 'POST', url: baseUrl }).flush({}, { status: 503, statusText: 'Unavailable' });
    await adding;

    fixture.componentRef.setInput('groupId', otherGroupId);
    expect(component.workspace()).toBeNull();
    fixture.detectChanges();
    const otherUrl = `/api/ui/consolidation/groups/${otherGroupId}/members`;
    const otherHistory = { ...workspace([member()]), groupId: otherGroupId };
    http.expectOne(`${otherUrl}?page=0&pageSize=25`).flush(otherHistory);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(component.draft().clientId).toBe('');
    expect(fixture.nativeElement.textContent).toContain('Recovery checks the group where the membership was submitted.');

    const exactLookup = `${baseUrl}?page=0&pageSize=25&clientId=${clientId}&effectiveFrom=2026-01-01`;
    const wrongGroup = component.recoverMembership();
    http.expectOne({ method: 'GET', url: exactLookup }).flush(otherHistory);
    await wrongGroup;
    expect(component.submission().command.uncertain()).toBe(true);

    const exactGroup = component.recoverMembership();
    http.expectOne({ method: 'GET', url: exactLookup }).flush(workspace([member()]));
    await exactGroup;
    fixture.detectChanges();
    expect(component.submission().command.uncertain()).toBe(false);
    expect(fixture.nativeElement.textContent).toContain('The exact submitted membership was found in the original group history.');
    http.expectNone({ method: 'GET', url: `${otherUrl}?page=0&pageSize=25` });
    http.expectNone(request => request.method === 'POST');
  });

  it('discards the former session’s pending membership and ignores a late response', async () => {
    const { fixture, component } = await open();
    fillMembership(component);
    const adding = component.addMember();
    const original = http.expectOne({ method: 'POST', url: baseUrl });
    const session = TestBed.inject(SessionService);
    session.clear();
    session.current.set({ userId: actorId, firmId, generation: '2', staff: true });
    expect(component.workspace()).toBeNull();
    fixture.detectChanges();
    http.expectOne(`${baseUrl}?page=0&pageSize=25`).flush(workspace());
    original.flush({}, { status: 503, statusText: 'Unavailable' });
    await adding;
    await fixture.whenStable();
    fixture.detectChanges();
    expect(component.submission().pending()).toBeNull();
    expect(component.draft().evidenceReference).toBe('');
    expect(fixture.nativeElement.textContent).not.toContain('Membership outcome needs review');
    await component.recoverMembership();
    http.expectNone(request => request.urlWithParams.includes('clientId='));
  });
});
