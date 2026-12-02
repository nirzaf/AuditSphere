import { Component, DestroyRef, ElementRef, afterNextRender, inject, input, signal } from '@angular/core';

export interface PageSection { id: string; label: string }

/**
 * A sticky tab bar for long record pages. Every section stays rendered on the page; a tab scrolls to its section,
 * moves focus there for keyboard users and highlights the section currently in view.
 */
@Component({
  selector: 'audit-section-tabs',
  template: `
    <nav class="section-tabs" [attr.aria-label]="label()">
      @let page = recordUrl;
      @for (s of sections(); track s.id) {
        <a [attr.href]="page + '#' + s.id" [attr.aria-current]="active() === s.id ? 'location' : null" (click)="follow($event, s.id)">{{ s.label }}</a>
      }
    </nav>
  `,
  styles: `
    :host { position: sticky; top: var(--as-shell-header-height, 4rem); z-index: 6; display: block; margin: 0 0 1.25rem;
      background: var(--as-canvas, #f3f6f9); }
    .section-tabs { display: flex; gap: 0; margin: 0; overflow-x: auto; overflow-y: hidden; scrollbar-width: none;
      border-bottom: 1px solid var(--as-line-strong, #c7d2de); }
    a { flex: none; display: inline-flex; align-items: center; min-height: 44px; padding: 0 .9rem; color: var(--as-ink-soft, #315476);
      font-size: .875rem; font-weight: 550; text-decoration: none; white-space: nowrap; border-bottom: 2px solid transparent;
      margin-bottom: -1px; transition: color .15s, border-color .15s; }
    a:hover { color: var(--as-ink, #12385d); border-bottom-color: var(--as-line-strong, #c7d2de); }
    a[aria-current] { color: var(--as-accent-ink, #1e4fa8); border-bottom-color: var(--as-accent-ink, #1e4fa8); font-weight: 650; }
    a:focus-visible { outline-offset: -3px; }
    @media (max-width: 700px) { :host { top: 0; } }
    @media (prefers-reduced-motion: reduce) { a { transition: none; } }
  `,
})
export class SectionTabs {
  readonly sections = input.required<readonly PageSection[]>();
  readonly label = input('Sections on this page');
  readonly active = signal<string | null>(null);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private frame = 0;
  private destroyed = false;
  private readonly settleTimers = new Set<number>();
  private readonly settleStops: Array<{ name: 'wheel' | 'touchstart' | 'keydown'; listener: () => void }> = [];

  constructor() {
    const onScroll = () => {
      if (this.frame) return;
      this.frame = requestAnimationFrame(() => { this.frame = 0; this.track(); });
    };
    afterNextRender(() => {
      window.addEventListener('scroll', onScroll, { passive: true });
      const fragment = window.location.hash.slice(1);
      const focus = document.activeElement;
      if (this.sections().some(section => section.id === fragment) && (focus === document.body || focus?.id === 'main'))
        this.jump(fragment);
      else this.track();
    });
    inject(DestroyRef).onDestroy(() => {
      this.destroyed = true;
      window.removeEventListener('scroll', onScroll);
      if (this.frame) cancelAnimationFrame(this.frame);
      this.cancelSettling();
    });
  }

  protected get recordUrl(): string {
    return window.location.href.split('#', 1)[0];
  }

  protected follow(event: MouseEvent, id: string): void {
    if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    this.jump(id);
  }

  /**
   * Jumps straight to the section, then briefly re-aligns it while sections that load on idle above it finish
   * rendering. An instant jump never passes through sections that load on view, so it does not trigger them.
   */
  private jump(id: string): void {
    const target = document.getElementById(id);
    if (!target) return;
    this.cancelSettling();
    const align = () => {
      const offset = this.host.nativeElement.getBoundingClientRect().height + this.stickyTop() + 12;
      const top = target.getBoundingClientRect().top + window.scrollY - offset;
      if (Math.abs(top - window.scrollY) > 4) window.scrollTo({ top, behavior: 'auto' });
    };
    align();
    if (!target.hasAttribute('tabindex')) target.setAttribute('tabindex', '-1');
    target.focus({ preventScroll: true });
    this.active.set(id);
    let settles = 0;
    const stop = () => { settles = Number.MAX_SAFE_INTEGER; this.cancelSettling(); };
    for (const name of ['wheel', 'touchstart', 'keydown'] as const) {
      window.addEventListener(name, stop, { once: true, passive: true });
      this.settleStops.push({ name, listener: stop });
    }
    const settle = () => {
      if (this.destroyed || settles++ >= 6) { this.cancelSettling(); return; }
      align();
      const timer = window.setTimeout(() => {
        this.settleTimers.delete(timer);
        settle();
      }, 200);
      this.settleTimers.add(timer);
    };
    const timer = window.setTimeout(() => {
      this.settleTimers.delete(timer);
      settle();
    }, 200);
    this.settleTimers.add(timer);
  }

  private stickyTop(): number {
    return parseFloat(window.getComputedStyle(this.host.nativeElement).top) || 0;
  }

  private cancelSettling(): void {
    for (const timer of this.settleTimers) window.clearTimeout(timer);
    this.settleTimers.clear();
    for (const stop of this.settleStops) window.removeEventListener(stop.name, stop.listener);
    this.settleStops.length = 0;
  }

  /** The last section whose top has passed the bottom of the tab bar is the one being read. */
  private track(): void {
    const line = this.host.nativeElement.getBoundingClientRect().bottom + 24;
    let current: string | null = null;
    for (const s of this.sections()) {
      const el = document.getElementById(s.id);
      if (!el) continue;
      if (current === null || el.getBoundingClientRect().top <= line) current = s.id;
      else break;
    }
    this.active.set(current);
  }
}
