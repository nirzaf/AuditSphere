import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { describe, expect, it, vi } from 'vitest';
import { Api } from '../../core/api';
import { SessionService } from '../../core/session';
import { ConsolidationOwnership, decodeOwnershipWorkspace } from './ownership';

const scopeId = '11111111-1111-4111-8111-111111111111';
const groupId = '22222222-2222-4222-8222-222222222222';
const parentId = '33333333-3333-4333-8333-333333333333';
const childId = '44444444-4444-4444-8444-444444444444';
const edgeId = '55555555-5555-4555-8555-555555555555';
function payload() {
  return { accessMode: 'OPERATIONAL', accessReason: null, scopeId, groupId, groupName: 'Synthetic group', scopeVersion: 1, groupRevision: 7, currentGroupRevision: 7,
    scopeStatus: 'DRAFT', scopeMethod: 'RESTRICTED', canAddOwnership: true, page: 0, pageSize: 25, total: 0, interests: [],
    eligibleMembers: [{ clientId: parentId, legalName: 'Synthetic parent', membershipWindows: [
      { effectiveFrom: '2026-01-01', effectiveTo: null }] },
      { clientId: childId, legalName: 'Synthetic child', membershipWindows: [
        { effectiveFrom: '2026-01-01', effectiveTo: null }] }] };
}
describe('consolidation ownership evidence', () => {
  afterEach(() => TestBed.resetTestingModule());
  it('keeps keyboard focus on the ownership heading while a page read clears and replaces the list', () => {
    const firstPage = { ...payload(), total: 26, interests: [{
      id: edgeId, parentClientId: parentId, parentLegalName: 'Synthetic parent', childClientId: childId,
      childLegalName: 'Synthetic child', effectiveFrom: '2026-01-01', effectiveTo: null,
      ownershipPercent: '75', economicInterestPercent: '75', controlAssessment: 'CONTROLLED',
      method: 'EVIDENCED-METHOD', evidenceReference: 'OWNERSHIP-01', status: 'APPROVED',
    }] };
    const secondPage = { ...firstPage, page: 1, interests: [{ ...firstPage.interests[0], id: '66666666-6666-4666-8666-666666666666' }] };
    const data = signal<ReturnType<typeof decodeOwnershipWorkspace> | null>(decodeOwnershipWorkspace(firstPage));
    const loading = signal(false);
    const resource = { data, loading, error: signal(''), reload: vi.fn() };
    let readUrl = () => '';
    const api = {
      resource: vi.fn((url: () => string) => { readUrl = url; return resource; }),
      command: vi.fn(), get: vi.fn(),
    };
    TestBed.configureTestingModule({ imports: [ConsolidationOwnership], providers: [
      { provide: Api, useValue: api }, { provide: SessionService, useValue: { invalidation: signal(0) } },
    ] });
    const fixture = TestBed.createComponent(ConsolidationOwnership);
    fixture.componentRef.setInput('scopeId', scopeId);
    fixture.detectChanges();
    const host = fixture.nativeElement as HTMLElement;
    const heading = host.querySelector('#ownership-heading');
    const next = [...host.querySelectorAll<HTMLButtonElement>('button')]
      .find(button => button.textContent?.includes('Next relationships'))!;

    next.focus();
    next.click();
    expect(readUrl()).toBe(`/api/ui/consolidation/scopes/${scopeId}/ownership-interests?page=1&pageSize=25`);
    expect(document.activeElement).toBe(heading);

    loading.set(true);
    data.set(null);
    fixture.detectChanges();
    expect(host.contains(heading)).toBe(true);
    expect(document.activeElement).toBe(heading);

    data.set(decodeOwnershipWorkspace(secondPage));
    loading.set(false);
    fixture.detectChanges();
    expect(document.activeElement).toBe(heading);
    expect(host.textContent).toContain('Page 2');
    expect(api.command).not.toHaveBeenCalled();
    fixture.destroy();
  });

  it('shows the projected read-only reason and hides ownership entry controls', () => {
    const reason = 'Synthetic group ownership is under administrator review';
    const readonly = decodeOwnershipWorkspace({ ...payload(), accessMode: 'READ_ONLY', accessReason: reason,
      canAddOwnership: false, eligibleMembers: [] });
    const resource = { data: signal(readonly), loading: signal(false), error: signal(''), reload: vi.fn() };
    const api = { resource: vi.fn(() => resource), command: vi.fn(), get: vi.fn() };
    TestBed.configureTestingModule({ imports: [ConsolidationOwnership], providers: [
      { provide: Api, useValue: api }, { provide: SessionService, useValue: { invalidation: signal(0) } },
    ] });
    const fixture = TestBed.createComponent(ConsolidationOwnership);
    fixture.componentRef.setInput('scopeId', scopeId);
    fixture.detectChanges();
    const host = fixture.nativeElement as HTMLElement;
    expect(host.textContent).toContain(reason);
    expect(host.querySelector('form')).toBeNull();
    expect(api.command).not.toHaveBeenCalled();
    fixture.destroy();
  });

  it('sends exact percentage points and current revision, then fences an unknown outcome until exact saved recovery', async () => {
    const data = signal(decodeOwnershipWorkspace(payload()));
    const resource = { data, loading: signal(false), error: signal(''), reload: vi.fn() };
    const api = { resource: vi.fn(() => resource),
      command: vi.fn().mockResolvedValue({ ok: false, unknown: true, code: 'outcome.unknown', status: 0, message: 'Unknown outcome.' }),
      get: vi.fn() };
    TestBed.configureTestingModule({ imports: [ConsolidationOwnership], providers: [
      { provide: Api, useValue: api }, { provide: SessionService, useValue: { invalidation: signal(0) } },
    ] });
    const fixture = TestBed.createComponent(ConsolidationOwnership);
    fixture.componentRef.setInput('scopeId', scopeId);
    fixture.detectChanges();
    const c = fixture.componentInstance;
    c.parentClientId = parentId; c.childClientId = childId; c.effectiveFrom = '2026-01-01';
    c.ownershipPercent = '73.123456'; c.economicInterestPercent = '66.500000';
    c.controlAssessment = 'CONTROLLED'; c.method = 'EVIDENCED-METHOD'; c.evidenceReference = 'OWNERSHIP-01'; c.reviewed = true;
    await c.addOwnership();
    expect(api.command).toHaveBeenCalledWith(`/api/ui/consolidation/scopes/${scopeId}/ownership-interests`,
      expect.objectContaining({ parentClientId: parentId, childClientId: childId, ownershipPercent: '73.123456',
        economicInterestPercent: '66.500000', expectedGroupRevision: 7, reviewed: true }), 'POST');
    c.reviewed = true;
    await c.addOwnership();
    expect(api.command).toHaveBeenCalledTimes(1);
    const saved = decodeOwnershipWorkspace({ ...payload(), total: 1, interests: [{
      id: edgeId, parentClientId: parentId, parentLegalName: 'Synthetic parent', childClientId: childId,
      childLegalName: 'Synthetic child', effectiveFrom: '2026-01-01', effectiveTo: null,
      ownershipPercent: '73.123456', economicInterestPercent: '66.5', controlAssessment: 'CONTROLLED',
      method: 'EVIDENCED-METHOD', evidenceReference: 'OWNERSHIP-01', status: 'APPROVED',
    }] });
    api.get.mockResolvedValue(saved);
    await c.recover();
    expect(c.cmd().uncertain()).toBe(false);
    expect(api.command).toHaveBeenCalledTimes(1);
    data.set(saved);
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('73.123456%');
    expect(fixture.nativeElement.textContent).toContain('66.5%');
  });
  it('rejects a mutation projection for a stale scope and binary numeric percentages', () => {
    expect(() => decodeOwnershipWorkspace({ ...payload(), currentGroupRevision: 8 })).toThrow();
    expect(() => decodeOwnershipWorkspace({ ...payload(), interests: [{ id: edgeId,
      parentClientId: parentId, parentLegalName: 'Parent', childClientId: childId, childLegalName: 'Child',
      effectiveFrom: '2026-01-01', effectiveTo: null, ownershipPercent: 73.123456, economicInterestPercent: '66.5',
      controlAssessment: 'CONTROLLED', method: 'METHOD', evidenceReference: 'REF', status: 'APPROVED' }] })).toThrow();
  });
  it('requires a finite relationship to fit inside one approved finite membership window', async () => {
    const finitePayload = { ...payload(), eligibleMembers: payload().eligibleMembers.map(member => ({
      ...member, membershipWindows: [{ effectiveFrom: '2026-01-01', effectiveTo: '2026-06-30' }],
    })) };
    const data = signal(decodeOwnershipWorkspace(finitePayload));
    const resource = { data, loading: signal(false), error: signal(''), reload: vi.fn() };
    const api = { resource: vi.fn(() => resource),
      command: vi.fn().mockResolvedValue({ ok: true, value: edgeId }), get: vi.fn() };
    TestBed.configureTestingModule({ imports: [ConsolidationOwnership], providers: [
      { provide: Api, useValue: api }, { provide: SessionService, useValue: { invalidation: signal(0) } },
    ] });
    const fixture = TestBed.createComponent(ConsolidationOwnership);
    fixture.componentRef.setInput('scopeId', scopeId);
    fixture.detectChanges();
    const c = fixture.componentInstance;
    c.parentClientId = parentId; c.childClientId = childId; c.effectiveFrom = '2026-01-01';
    c.ownershipPercent = '75'; c.economicInterestPercent = '75';
    c.controlAssessment = 'CONTROLLED'; c.method = 'METHOD'; c.evidenceReference = 'REF'; c.reviewed = true;
    await c.addOwnership();
    expect(api.command).not.toHaveBeenCalled();
    expect(c.validation()).toContain('membership windows cover the full relationship period');
    c.effectiveTo = '2026-06-30'; c.reviewed = true;
    await c.addOwnership();
    expect(api.command).toHaveBeenCalledWith(`/api/ui/consolidation/scopes/${scopeId}/ownership-interests`,
      expect.objectContaining({ effectiveFrom: '2026-01-01', effectiveTo: '2026-06-30' }), 'POST');
  });
});
