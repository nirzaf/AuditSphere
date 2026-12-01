import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter, Router } from '@angular/router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { WorkspaceNavigation } from './workspace-navigation';
import { NAVIGATION } from '../navigation';
import { SessionService } from './session';
import { WorkspaceAvailability, type WorkspaceAvailabilityView } from './workspace-availability';

@Component({ template: '' })
class Blank {}

const ENGAGEMENT = '/app/engagements/aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';
const PROPOSAL = '/app/practice/proposals/bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb';
const actor = { userId: '11111111-1111-4111-8111-111111111111', firmId: '22222222-2222-4222-8222-222222222222',
  generation: '1', staff: true };
const allDestinations = NAVIGATION.flatMap(group => group.items.map(item => item.id));

describe('workspace navigation selection and disclosure', () => {
  afterEach(() => TestBed.resetTestingModule());

  async function setup(url: string, destinations = allDestinations) {
    const snapshot: WorkspaceAvailabilityView = {
      ...actor, destinations, tasks: 'available', reviews: 'available', templates: 'available', validForMs: 30000,
    };
    const current = signal<WorkspaceAvailabilityView | null>(snapshot);
    const state = signal('ready');
    const refresh = vi.fn();
    TestBed.configureTestingModule({
      imports: [WorkspaceNavigation],
      providers: [
        provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: '**', component: Blank }]),
        { provide: WorkspaceAvailability, useValue: { current, state, refresh } },
      ],
    });
    const router = TestBed.inject(Router);
    const session = TestBed.inject(SessionService);
    session.current.set(actor);
    await router.navigateByUrl(url);
    const fixture = TestBed.createComponent(WorkspaceNavigation);
    await fixture.whenStable();
    const root = fixture.nativeElement as HTMLElement;
    const disclosure = (id: string) => root.querySelector<HTMLButtonElement>(`[data-sidebar-group="${id}"] button.disclosure`)!;
    const links = () => [...root.querySelectorAll('a')];
    const marked = () => links().filter(item => item.hasAttribute('aria-current'))
      .map(item => [item.textContent?.trim(), item.getAttribute('aria-current')]);
    const permitted = (items: string[]) => current.set({ ...snapshot, destinations: items });
    return { fixture, session, router, disclosure, links, marked, root, current, permitted, state, refresh };
  }

  it.each([
    ['/', 'workspace', null, null],
    ['/app', 'workspace', 'Portfolio', 'page'],
    ['/app?search=x&page=1#results', 'workspace', 'Portfolio', 'page'],
    ['/app?view=progress', 'workspace', 'Client progress', 'page'],
    ['/ui/app?search=x&view=progress&page=4', 'workspace', 'Client progress', 'page'],
    ['/app/work', 'workspace', 'My work', 'page'],
    ['/app/finance/books', 'finance', 'Firm books', 'page'],
    ['/app/finance/invoices/synthetic', 'finance', 'Firm invoices', 'location'],
    ['/app/accounting/mappings', 'accounting', 'Mappings', 'page'],
    ['/app/accounting/remeasurement', 'accounting', 'FX remeasurement', 'page'],
    ['/app/accounting/evidence-extra', 'accounting', null, null],
    ['/app/accounting%2Freviews', null, null, null],
    ['/app/consolidation/scopes/aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', 'consolidation', 'Group consolidation', 'location'],
    [ENGAGEMENT, 'planning', null, null],
    [`${ENGAGEMENT}/tb-intake`, 'accounting', null, null],
    [`${ENGAGEMENT}/general-ledger`, 'accounting', null, null],
    [`${ENGAGEMENT}/audit-plan`, 'planning', null, null],
    [`${ENGAGEMENT}/pbc`, 'planning', null, null],
    [`${ENGAGEMENT}/confirmations`, 'planning', null, null],
    ['/app/audit/workpapers/synthetic', 'planning', null, null],
    ['/app/accounting/reviews', 'review', 'Audit file review', 'page'],
    ['/app/audit/library', 'library', 'Program library', 'page'],
    ['/app/administration/users', 'administration', 'Users & Access', 'page'],
    ['/app/profile', 'administration', null, null],
    [PROPOSAL, 'commercial', 'Opportunity pipeline', 'location'],
    [`${PROPOSAL}/history`, 'commercial', 'Opportunity pipeline', 'location'],
    ['/app/practice/leads/synthetic', 'commercial', 'Practice leads', 'location'],
  ])('selects the owning group and only the matching link at %s', async (url, group, label, current) => {
    const s = await setup(url);
    expect(s.root.querySelector('[aria-current="location"]')?.closest('[data-sidebar-group]')?.getAttribute('data-sidebar-group') ?? null)
      .toBe(group);
    expect(s.marked()).toEqual(label === null ? [] : [[label, current]]);
    expect([...s.root.querySelectorAll('button[aria-expanded="true"]')].map(el =>
      el.closest('[data-sidebar-group]')?.getAttribute('data-sidebar-group')))
      .toEqual(group && group !== 'workspace' ? [group] : []);
  });

  it('keeps a contextual group without a forbidden leaf and excludes both Portfolio links without its grant', async () => {
    const s = await setup(PROPOSAL, ['leads']);
    expect(s.disclosure('commercial').getAttribute('aria-current')).toBe('location');
    expect(s.links().map(link => link.textContent?.trim())).toEqual(['Practice leads']);
    expect(s.marked()).toEqual([]);
    await s.router.navigateByUrl('/app?view=progress');
    await s.fixture.whenStable();
    expect(s.root.querySelector('[aria-current]')).toBeNull();
    expect(s.root.querySelectorAll('a')).toHaveLength(0);
  });

  it('retains manual choices across availability renewal and reopens the current group after navigation', async () => {
    const s = await setup(PROPOSAL);
    const commercial = s.disclosure('commercial');
    const library = s.disclosure('library');
    expect(commercial.getAttribute('aria-expanded')).toBe('true');
    library.click();
    await s.fixture.whenStable();
    expect(commercial.getAttribute('aria-expanded')).toBe('false');
    expect(library.getAttribute('aria-expanded')).toBe('true');
    expect(s.router.url).toBe(PROPOSAL);
    expect(s.links().some(link => link.textContent?.includes('Opportunity pipeline'))).toBe(false);

    s.permitted([...allDestinations].reverse());
    await s.fixture.whenStable();
    expect(library.getAttribute('aria-expanded')).toBe('true');
    const technical = s.links().find(link => link.textContent?.includes('Technical library'))!;
    technical.focus();
    technical.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await s.fixture.whenStable();
    expect(library.getAttribute('aria-expanded')).toBe('false');
    expect(document.activeElement).toBe(library);
    await s.router.navigateByUrl(PROPOSAL + '?section=documents');
    await s.fixture.whenStable();
    expect(commercial.getAttribute('aria-expanded')).toBe('true');
  });

  it('removes revoked links, repairs their focus and clears disclosure across an unavailable or replaced session', async () => {
    const s = await setup('/app', ['portfolio', 'program-library', 'technical-library']);
    const library = s.disclosure('library');
    library.click();
    await s.fixture.whenStable();
    const technical = s.links().find(link => link.textContent?.includes('Technical library'))!;
    technical.focus();
    expect(document.activeElement).toBe(technical);
    s.permitted(['portfolio', 'program-library']);
    await s.fixture.whenStable();
    expect(technical.isConnected).toBe(false);
    expect(document.activeElement).toBe(library);
    expect(library.getAttribute('aria-expanded')).toBe('true');

    s.current.set(null);
    s.state.set('unavailable');
    await s.fixture.whenStable();
    expect(s.links()).toHaveLength(0);
    expect(s.root.querySelectorAll('button.disclosure')).toHaveLength(0);
    const retry = s.root.querySelector('button.retry') as HTMLButtonElement;
    expect(document.activeElement).toBe(retry);
    retry.click();
    expect(s.refresh).toHaveBeenCalledOnce();
    s.session.current.set({ ...actor, generation: '2' });
    s.session.invalidation.update(value => value + 1);
    s.state.set('ready');
    s.permitted(['program-library']);
    await s.fixture.whenStable();
    expect(s.disclosure('library').getAttribute('aria-expanded')).toBe('false');

    s.session.current.set({ ...actor, staff: false });
    await s.fixture.whenStable();
    expect(s.links().map(link => link.textContent?.trim())).toEqual(['Client portal']);
    expect(s.root.querySelectorAll('button.disclosure')).toHaveLength(0);
  });
});
