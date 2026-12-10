import { afterEach, describe, expect, it } from 'vitest';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { SessionService } from '../../core/session';
import { WorkflowTaskCreate } from './workflow-task-create';

const engagement = '11111111-1111-4111-8111-111111111111';
const user = '22222222-2222-4222-8222-222222222222';
const task = '33333333-3333-4333-8333-333333333333';
const mapping = '44444444-4444-4444-8444-444444444444';
const phases = [
  { index: 1, code: 'CLIENT_ONBOARDING', label: 'Client Onboarding' },
  { index: 2, code: 'AUDIT_PLANNING', label: 'Audit Planning' },
];
const url = `/api/ui/engagements/${engagement}/workflow/tasks`;
const mappingOptionsUrl = `${url}/mapping-options`;

describe('manual engagement workflow-task creation', () => {
  afterEach(() => { sessionStorage.clear(); TestBed.resetTestingModule(); });

  function setup() {
    TestBed.configureTestingModule({ imports: [WorkflowTaskCreate], providers: [provideHttpClient(), provideHttpClientTesting()] });
    const session = TestBed.inject(SessionService);
    session.current.set({ userId: user, firmId: user, generation: '1', staff: true });
    const fixture = TestBed.createComponent(WorkflowTaskCreate);
    fixture.componentRef.setInput('engagementId', engagement);
    fixture.componentRef.setInput('phases', phases);
    fixture.detectChanges(); TestBed.tick();
    return { fixture, component: fixture.componentInstance, http: TestBed.inject(HttpTestingController) };
  }

  it('sends an optional designation when the required box is cleared and resets it after creation', async () => {
    const { fixture, component, http } = setup();
    component.title = 'Courtesy call'; component.phase = 'AUDIT_PLANNING'; component.requiredTask = false;
    const saving = component.submit();
    const post = http.expectOne((request) => request.url === url && request.method === 'POST');
    expect(post.request.body.requiredTask).toBe(false);
    post.flush({ value: task }); await saving;
    expect(component.requiredTask).toBe(true);
    http.verify(); fixture.destroy();
  });

  it('posts a MANUAL task payload using the server phase and refreshes after a confirmed create', async () => {
    const { fixture, component, http } = setup();
    component.title = 'Prepare lead schedule'; component.phase = 'AUDIT_PLANNING';
    component.ordinal = 3; component.dueDate = '2026-11-05'; component.plannedEffortMinutes = 90;
    let created = false; component.created.subscribe(() => { created = true; });
    const saving = component.submit();
    const post = http.expectOne((request) => request.url === url && request.method === 'POST');
    expect(post.request.body).toMatchObject({ title: 'Prepare lead schedule', phase: 'AUDIT_PLANNING', ordinal: 3,
      dueDate: '2026-11-05', plannedEffortMinutes: 90, assigneeUserId: null, mappingVersionId: null,
      fsliCode: null, assignedRole: null, requiredTask: true });
    expect(post.request.body.idempotencyKey).toMatch(/^[0-9a-f-]{36}$/i);
    post.flush({ value: task }); await saving;
    expect(created).toBe(true); expect(component.pending()).toBeNull();
    expect(component.message()).toContain(task); expect(Object.keys(sessionStorage)).not.toContain(`auditsphere.workflow-task-create:${user}:${user}:${engagement}`);
    http.verify(); fixture.destroy();
  });

  it('pins the selected destination to the exact current approved mapping', async () => {
    const { fixture, component, http } = setup();
    component.title = 'Prepare cash lead schedule';
    component.loadMappingOptions();
    http.expectOne(mappingOptionsUrl).flush({ engagementId: engagement, mappingVersionId: mapping,
      fsliCodes: ['CASH', 'REVENUE'], truncated: false });
    component.fsliCode = 'CASH';

    const saving = component.submit();
    const post = http.expectOne((request) => request.url === url && request.method === 'POST');
    expect(post.request.body).toMatchObject({ title: 'Prepare cash lead schedule', mappingVersionId: mapping, fsliCode: 'CASH' });
    post.flush({ value: task }); await saving;
    expect(component.fsliCode).toBe('');
    http.verify(); fixture.destroy();
  });

  it('retains the exact mapping lineage and idempotency key when creation outcome is unknown', async () => {
    const { fixture, component, http } = setup();
    component.title = 'Review cash lead schedule';
    component.loadMappingOptions();
    http.expectOne(mappingOptionsUrl).flush({ engagementId: engagement, mappingVersionId: mapping,
      fsliCodes: ['CASH'], truncated: false });
    component.fsliCode = 'CASH';

    const first = component.submit();
    const initial = http.expectOne((request) => request.url === url && request.method === 'POST');
    const original = initial.request.body;
    initial.flush({}, { status: 503, statusText: 'Synthetic lost response' }); await first;
    expect(component.pending()?.request).toEqual(original);
    expect(component.pending()?.request).toMatchObject({ mappingVersionId: mapping, fsliCode: 'CASH' });
    const retry = component.retry();
    const replay = http.expectOne((request) => request.url === url && request.method === 'POST');
    expect(replay.request.body).toEqual(original);
    replay.flush({ value: task }); await retry;
    http.verify(); fixture.destroy();
  });

  it('rejects mapping choices returned for a different engagement before task submission', async () => {
    const { fixture, component, http } = setup();
    component.title = 'Prepare scoped lead schedule';
    component.loadMappingOptions();
    http.expectOne(mappingOptionsUrl).flush({ engagementId: user, mappingVersionId: mapping,
      fsliCodes: ['CASH'], truncated: false });
    expect(component.mappingOptions()).toBeNull();
    expect(component.fsliCode).toBe('');
    expect(component.mappingMessage()).toContain('could not be validated');

    const saving = component.submit();
    const post = http.expectOne((request) => request.url === url && request.method === 'POST');
    expect(post.request.body).toMatchObject({ mappingVersionId: null, fsliCode: null });
    post.flush({ value: task }); await saving;
    http.verify(); fixture.destroy();
  });

  it('rejects an ambiguous mapping destination list and never submits the selected code', async () => {
    const { fixture, component, http } = setup();
    component.title = 'Prepare scoped lead schedule';
    component.loadMappingOptions();
    http.expectOne(mappingOptionsUrl).flush({ engagementId: engagement, mappingVersionId: mapping,
      fsliCodes: ['CASH', 'CASH'], truncated: false });
    expect(component.mappingOptions()).toBeNull();
    expect(component.mappingMessage()).toContain('could not be validated');

    component.fsliCode = 'CASH';
    await component.submit();
    expect(component.message()).toContain('Refresh the approved mapping choices');
    http.expectNone((request) => request.url === url && request.method === 'POST');
    http.verify(); fixture.destroy();
  });

  it('retains and deliberately replays the exact payload and key after an uncertain outcome', async () => {
    const { fixture, component, http } = setup();
    component.title = 'Review planning evidence'; component.phase = 'AUDIT_PLANNING';
    const first = component.submit();
    const initial = http.expectOne((request) => request.url === url && request.method === 'POST');
    const requestBody = initial.request.body;
    initial.flush({}, { status: 503, statusText: 'Synthetic lost response' }); await first;
    expect(component.pending()?.request).toEqual(requestBody);
    const retry = component.retry();
    const replay = http.expectOne((request) => request.url === url && request.method === 'POST');
    expect(replay.request.body).toEqual(requestBody);
    replay.flush({ value: task }); await retry;
    expect(component.pending()).toBeNull(); http.verify(); fixture.destroy();
  });

  it('does not claim a server-denied creation succeeded or retain a refused request', async () => {
    const { fixture, component, http } = setup();
    component.title = 'Restricted task';
    const saving = component.submit();
    http.expectOne((request) => request.url === url && request.method === 'POST')
      .flush({ code: 'scope.denied', message: 'Access denied.' }, { status: 403, statusText: 'Forbidden' });
    await saving;
    expect(component.pending()).toBeNull(); expect(component.failed()).toBe(true);
    expect(component.message()).toBe('Access denied.'); http.verify(); fixture.destroy();
  });
});
