import {
  afterNextRender, afterRenderEffect, Component, computed, ElementRef, inject, Injector, input,
  linkedSignal, output,
} from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, PRIMARY_OUTLET, Router, RouterLink, RouterLinkActive } from '@angular/router';
import { filter } from 'rxjs';
import { SIDEBAR_NAVIGATION, sidebarSelection, type SidebarGroupId } from '../navigation';
import { SessionService } from './session';
import { WorkspaceAvailability } from './workspace-availability';
import { WorkspaceNavigationIcon } from './workspace-navigation-icon';

let navigationInstance = 0;
interface FocusedEntry {
  element: HTMLElement;
  group: string;
  item: string | undefined;
  owner: string;
}

/** Presentation links only; the API owns every record and action permission. */
@Component({
  selector: 'audit-workspace-navigation',
  imports: [RouterLink, RouterLinkActive, WorkspaceNavigationIcon],
  template: `
    <nav class="workspace-navigation" [class.compact-navigation]="compactNavigation()" aria-label="Workspace navigation"
      (focusin)="rememberFocus($event)" (focusout)="releaseFocus($event)">
      @if (session.current()?.staff) {
        @if (availability.state() === 'loading') { <p role="status">Loading available destinations.</p> }
        @if (availability.state() === 'unavailable') {
          <p role="alert">Navigation is temporarily unavailable.</p>
          <button class="nav-row retry" type="button" (click)="availability.refresh()">Retry</button>
        }
        @let groups = nav();
        @let utility = firstUtility();
        @for (group of groups; track group.id) {
          <div class="nav-group" [class.utility-start]="group.id === utility" [attr.data-sidebar-group]="group.id">
            @if (group.id === 'workspace') {
              <h2 class="workspace-heading" [attr.aria-current]="isCurrentGroup(group.id) ? 'location' : null">Workspace</h2>
            } @else {
              <h2 class="group-heading">
                <button type="button" class="nav-row disclosure" [class.current-section]="isCurrentGroup(group.id)"
                  [attr.aria-current]="isCurrentGroup(group.id) ? 'location' : null"
                  [attr.aria-expanded]="!compactNavigation() && expandedGroup() === group.id"
                  [attr.aria-controls]="groupListId(group.id)"
                  [attr.aria-label]="compactNavigation() ? group.title : null"
                  [attr.title]="compactNavigation() ? group.title : null"
                  (click)="activateGroup(group.id, $event)" (keydown.escape)="collapseGroup(group.id, $event)">
                  <audit-nav-icon [name]="group.icon" />
                  <span class="nav-label">{{ group.title }}</span>
                  @if (!compactNavigation()) { <span class="chevron" aria-hidden="true"></span> }
                </button>
              </h2>
            }
            @let showLinks = group.id === 'workspace' || (!compactNavigation() && expandedGroup() === group.id);
            <ul [id]="groupListId(group.id)" [hidden]="!showLinks">
              @if (showLinks) {
                @for (item of group.items; track item.id) {
                  <li>
                    <a class="nav-row" [class.child-link]="group.id !== 'workspace'" [routerLink]="item.path"
                      [queryParams]="item.queryParams ?? null" queryParamsHandling="replace"
                      [attr.aria-current]="selection()?.itemId === item.id ? selection()?.current : null"
                      [attr.aria-label]="compactNavigation() ? item.label : null"
                      [attr.title]="compactNavigation() ? item.label : null" [attr.data-sidebar-item]="item.id"
                      (keydown.escape)="collapseGroup(group.id, $event)">
                      @if (group.id === 'workspace') { <audit-nav-icon [name]="item.icon" /> }
                      <span class="nav-label">{{ item.label }}</span>
                    </a>
                  </li>
                }
              }
            </ul>
          </div>
        }
        <p class="access-note">Your access follows current AuditSphere assignments.</p>
      } @else if (session.current()) {
        <h2 class="workspace-heading">Your workspace</h2>
        <a class="nav-row" routerLink="/portal" routerLinkActive="active" ariaCurrentWhenActive="page"
          [attr.aria-label]="compactNavigation() ? 'Client portal' : null"
          [attr.title]="compactNavigation() ? 'Client portal' : null">
          <audit-nav-icon name="globe" /><span class="nav-label">Client portal</span>
        </a>
        <p class="access-note">Only your assigned requests and shared documents are available.</p>
      }
    </nav>
  `,
  styles: `
    :host { display: flex; min-block-size: 100%; min-inline-size: 0; }
    nav { display: flex; flex: 1; flex-direction: column; align-items: stretch; gap: .25rem; min-inline-size: 0; margin: 0; }
    .nav-group { min-inline-size: 0; }
    .group-heading, ul { margin: 0; padding: 0; list-style: none; }
    .workspace-heading { margin: 0 0 .25rem; padding-inline: .5rem; font-size: .75rem;
      font-weight: 600; color: var(--as-shell-muted, #cbd5e1); overflow-wrap: anywhere; }
    .workspace-heading[aria-current='location'] { color: var(--as-shell-text, #f8fafc); }
    .nav-row { display: flex; align-items: center; gap: .5rem; width: 100%; min-height: 44px; min-width: 0;
      padding: .5rem; box-sizing: border-box; border: 1px solid transparent; border-radius: 8px;
      background: transparent; color: var(--as-shell-text, #f8fafc); font: inherit; font-size: .875rem;
      font-weight: 400; line-height: 1.35; text-align: start; text-decoration: none; overflow-wrap: anywhere; }
    .disclosure { font-weight: 500; }
    .nav-row audit-nav-icon, .chevron { flex: none; }
    .nav-row .nav-label { min-width: 0; }
    .nav-row:hover { background: var(--as-shell-raised, #1e293b); }
    .child-link { padding-inline-start: 1.5rem; color: var(--as-shell-muted, #cbd5e1); }
    .current-section, a[aria-current='location'] { background: var(--as-shell-raised, #1e293b);
      border-inline-start: 3px solid var(--as-shell-muted, #cbd5e1); }
    a[aria-current='page'] { background: var(--as-shell-active, #1d4ed8);
      color: var(--as-shell-text, #f8fafc); border-inline-start: 3px solid var(--as-shell-text, #f8fafc); }
    .nav-row:focus-visible { outline: 3px solid var(--as-shell-text, #f8fafc); outline-offset: -3px; }
    .chevron { margin-inline-start: auto; margin-inline-end: .125rem; width: .45rem; height: .45rem;
      border-block-end: 1.5px solid currentColor; border-inline-end: 1.5px solid currentColor;
      transform: rotate(45deg) translateY(-1px); }
    [aria-expanded='true'] > .chevron { transform: rotate(225deg) translateY(-1px); }
    .utility-start { margin-block-start: auto; padding-block-start: .5rem;
      border-block-start: 1px solid var(--as-shell-border, #475569); }
    p { margin: .5rem .5rem 0; font-size: .8125rem; line-height: 1.4; overflow-wrap: anywhere;
      color: var(--as-shell-muted, #cbd5e1); }
    .access-note { font-size: .75rem; }
    .retry { width: auto; align-self: flex-start; }
    .compact-navigation .workspace-heading, .compact-navigation .nav-label, .compact-navigation .access-note { display: none; }
    .compact-navigation .nav-row { justify-content: center; padding-inline: .125rem; }
    @media (forced-colors: active) {
      .nav-row { color: LinkText; }
      button.nav-row { color: ButtonText; }
      .current-section, a[aria-current] { border-color: Highlight; }
      .nav-row:focus-visible { outline-color: Highlight; }
    }
  `,
})
export class WorkspaceNavigation {
  readonly session = inject(SessionService);
  readonly availability = inject(WorkspaceAvailability);
  readonly compactNavigation = input(false);
  readonly inDialog = input(false);
  readonly expandRequested = output<SidebarGroupId>();
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  private readonly router = inject(Router);
  private readonly listPrefix = `workspace-navigation-${++navigationInstance}`;
  private readonly successfulNavigation = toSignal(this.router.events.pipe(
    filter((event): event is NavigationEnd => event instanceof NavigationEnd),
  ));
  private readonly initialUrl = this.router.url;
  private readonly owner = computed(() => {
    const actor = this.session.current();
    return actor ? `${actor.firmId}:${actor.userId}:${actor.generation}:${actor.staff}:${this.session.invalidation()}` : '';
  });

  private readonly permittedGroups = computed(() => {
    const allowed = new Set(this.availability.current()?.destinations ?? []);
    return SIDEBAR_NAVIGATION.map(group => ({
      ...group,
      items: group.items.filter(item => allowed.has(item.destinationId)),
    })).filter(group => group.items.length > 0);
  });
  // Read the service's deadline as well as the reactive snapshot on every render.
  readonly nav = () => this.session.current()?.staff && this.availability.current() ? this.permittedGroups() : [];
  readonly firstUtility = () => this.nav().find(group => group.utility)?.id;
  readonly selection = computed(() => {
    const tree = this.router.parseUrl(this.successfulNavigation()?.urlAfterRedirects ?? this.initialUrl);
    const segments = tree.root.children[PRIMARY_OUTLET]?.segments ?? [];
    const path = '/' + segments.map(segment => encodeURIComponent(segment.path)).join('/');
    return sidebarSelection(path.replace(/^\/ui(?=\/|$)/, '') || '/', tree.queryParamMap.get('view') === 'progress');
  });
  private readonly expansion = linkedSignal({
    source: () => ({ owner: this.owner(), route: this.successfulNavigation(), groups: this.nav() }),
    computation: (next, previous): SidebarGroupId | null | undefined => {
      if (!previous || next.owner !== previous.source.owner || next.route !== previous.source.route) return undefined;
      const choice = previous.value;
      return choice && !next.groups.some(group => group.id === choice) ? undefined : choice;
    },
  });
  readonly expandedGroup = () => {
    const choice = this.expansion();
    if (choice !== undefined) return choice;
    const group = this.selection()?.groupId;
    return group && group !== 'workspace' && this.isCurrentGroup(group) ? group : null;
  };
  private lastFocus?: FocusedEntry;

  constructor() {
    afterRenderEffect(() => {
      const groups = this.nav();
      const owner = this.owner();
      const focus = this.lastFocus;
      if (!focus || focus.element.isConnected) return;
      this.lastFocus = undefined;
      const root = this.host.nativeElement;
      const page = root.ownerDocument;
      if (!root.isConnected || page.activeElement !== page.body) return;
      const survivingGroup = owner === focus.owner && groups.some(group => group.id === focus.group);
      const fallback = root.querySelector<HTMLElement>('nav a, nav button')
        ?? root.closest('[role="dialog"]')?.querySelector<HTMLElement>('mat-dialog-actions button')
        ?? page.getElementById('main');
      ((survivingGroup ? this.groupButton(focus.group) : null) ?? fallback)?.focus();
    });
  }

  isCurrentGroup(id: SidebarGroupId): boolean {
    return this.selection()?.groupId === id && this.nav().some(group => group.id === id);
  }

  groupListId(id: SidebarGroupId): string { return `${this.listPrefix}-${id}`; }

  activateGroup(id: SidebarGroupId, event: MouseEvent): void {
    if (!this.nav().some(group => group.id === id)) return;
    if (!this.compactNavigation()) {
      this.expansion.set(this.expandedGroup() === id ? null : id);
      return;
    }
    this.expansion.set(id);
    const owner = this.owner();
    const route = this.successfulNavigation();
    const button = event.currentTarget as HTMLButtonElement;
    const page = button.ownerDocument;
    const focusBefore = page.activeElement;
    this.expandRequested.emit(id);
    afterNextRender(() => {
      if (button.isConnected && !this.compactNavigation() && this.owner() === owner &&
          this.successfulNavigation() === route && page.activeElement === focusBefore &&
          this.nav().some(group => group.id === id)) button.focus();
    }, { injector: this.injector });
  }

  collapseGroup(id: SidebarGroupId, event: Event): void {
    if (this.inDialog() || this.compactNavigation() || this.expandedGroup() !== id) return;
    event.preventDefault();
    event.stopPropagation();
    this.expansion.set(null);
    this.groupButton(id)?.focus();
  }

  rememberFocus(event: FocusEvent): void {
    const element = (event.target as HTMLElement).closest<HTMLElement>('a,button');
    const group = element?.closest<HTMLElement>('[data-sidebar-group]')?.dataset['sidebarGroup'];
    this.lastFocus = element && group
      ? { element, group, item: element.dataset['sidebarItem'], owner: this.owner() }
      : undefined;
  }

  releaseFocus(event: FocusEvent): void {
    const focus = this.lastFocus;
    if (!focus || focus.element !== event.target) return;
    const group = this.nav().find(group => group.id === focus.group);
    // Removing the focused control may fire focusout with no destination; retain it for repair.
    if (event.relatedTarget || (focus.owner === this.owner() && group &&
      (!focus.item || group.items.some(item => item.id === focus.item)))) this.lastFocus = undefined;
  }

  private groupButton(id: string): HTMLButtonElement | null {
    return this.host.nativeElement.querySelector(`[data-sidebar-group="${id}"] button.disclosure`);
  }
}
