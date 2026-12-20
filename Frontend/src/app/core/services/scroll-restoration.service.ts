import { DestroyRef, Injectable, NgZone, PLATFORM_ID, inject } from '@angular/core';
import { isPlatformBrowser } from '@angular/common';
import { NavigationEnd, NavigationStart, Router } from '@angular/router';

interface ScrollPos { x: number; y: number; }

const STORAGE_KEY = 'souq-sofra:scroll-positions';
const STATE_KEY = 'scrollKey';
const MAX_ENTRIES = 50;
/** How long to wait for async content (API data) to grow the page before giving up. */
const RESTORE_TIMEOUT_MS = 4000;

/**
 * App-wide scroll handling (scrolling happens on window, not on a layout container):
 *  - New navigation (link / button / router.navigate) → scroll to top, or to #fragment if present.
 *  - Browser Back / Forward → restore the exact position of that history entry.
 *  - Page reload → restore the position the user was viewing before the reload.
 *
 * Each history entry gets a unique key stored in history.state (which survives reloads);
 * positions are kept in sessionStorage under that key. Restoration waits until the page is
 * tall enough to reach the saved offset (async API content), and stops if the user scrolls.
 */
@Injectable({ providedIn: 'root' })
export class ScrollRestorationService {
  private readonly router = inject(Router);
  private readonly zone = inject(NgZone);
  private readonly destroyRef = inject(DestroyRef);
  private readonly isBrowser = isPlatformBrowser(inject(PLATFORM_ID));

  private positions: Record<string, ScrollPos> = {};
  private currentKey: string | null = null;
  private currentPath: string | null = null;
  private lastTrigger: NavigationStart['navigationTrigger'] = 'imperative';
  private isFirstNavigation = true;
  private cancelRestore: (() => void) | null = null;

  init(): void {
    if (!this.isBrowser) return;
    if ('scrollRestoration' in history) history.scrollRestoration = 'manual';
    this.positions = this.load();

    const sub = this.router.events.subscribe(event => {
      if (event instanceof NavigationStart) {
        this.lastTrigger = event.navigationTrigger;
        // Window still shows the page we're leaving; capture it under the leaving entry's key.
        this.saveCurrent();
        this.persist();
      } else if (event instanceof NavigationEnd) {
        this.onNavigationEnd(event.urlAfterRedirects);
      }
    });

    this.zone.runOutsideAngular(() => {
      let frame = 0;
      const onScroll = () => {
        if (frame) return;
        frame = requestAnimationFrame(() => { frame = 0; this.saveCurrent(); });
      };
      const onHide = () => { this.saveCurrent(); this.persist(); };
      window.addEventListener('scroll', onScroll, { passive: true });
      window.addEventListener('pagehide', onHide);
      window.addEventListener('beforeunload', onHide);
      this.destroyRef.onDestroy(() => {
        sub.unsubscribe();
        window.removeEventListener('scroll', onScroll);
        window.removeEventListener('pagehide', onHide);
        window.removeEventListener('beforeunload', onHide);
      });
    });
  }

  private onNavigationEnd(url: string): void {
    this.cancelRestore?.();
    const existingKey: string | undefined = history.state?.[STATE_KEY];
    const path = url.split(/[?#]/)[0];
    const fragment = url.includes('#') ? decodeURIComponent(url.split('#')[1]) : null;
    const isReload = this.isFirstNavigation && !!existingKey;
    const isPop = this.lastTrigger === 'popstate' || this.lastTrigger === 'hashchange';
    const samePath = !this.isFirstNavigation && path === this.currentPath;
    this.isFirstNavigation = false;
    this.currentPath = path;

    if ((isPop || isReload) && existingKey) {
      this.currentKey = existingKey;
      const saved = this.positions[existingKey];
      if (saved) { this.restore(saved); return; }
      if (fragment) { this.scrollToFragment(fragment); return; }
      if (!samePath) window.scrollTo({ top: 0, left: 0, behavior: 'instant' as ScrollBehavior });
      return;
    }

    // Forward/new navigation: tag this history entry with a fresh key.
    this.currentKey = this.newKey();
    history.replaceState({ ...(history.state ?? {}), [STATE_KEY]: this.currentKey }, '');

    if (fragment) this.scrollToFragment(fragment);
    // Query-param-only changes on the same page (filters, tabs) keep the current position.
    else if (!samePath) window.scrollTo({ top: 0, left: 0, behavior: 'instant' as ScrollBehavior });
    this.saveCurrent();
  }

  /** Scroll to `pos`, waiting for async content to make the page tall enough. */
  private restore(pos: ScrollPos): void {
    this.zone.runOutsideAngular(() => {
      const started = performance.now();
      let frame = 0;
      let done = false;

      const reachable = () => {
        const el = document.scrollingElement ?? document.documentElement;
        return el.scrollHeight - window.innerHeight >= pos.y - 1;
      };
      const attempt = () => {
        if (done) return;
        window.scrollTo({ top: pos.y, left: pos.x, behavior: 'instant' as ScrollBehavior });
        if (reachable() || performance.now() - started > RESTORE_TIMEOUT_MS) finish();
      };
      const schedule = () => { if (!frame && !done) frame = requestAnimationFrame(() => { frame = 0; attempt(); }); };

      // If the user starts scrolling themselves, stop fighting them.
      const userAbort = () => finish();
      const observer = typeof ResizeObserver !== 'undefined' ? new ResizeObserver(schedule) : null;
      const poll = setInterval(schedule, 100);

      const finish = () => {
        if (done) return;
        done = true;
        if (frame) cancelAnimationFrame(frame);
        clearInterval(poll);
        observer?.disconnect();
        ['wheel', 'touchstart', 'keydown', 'mousedown'].forEach(e => window.removeEventListener(e, userAbort));
        this.cancelRestore = null;
        this.saveCurrent();
      };

      this.cancelRestore = finish;
      observer?.observe(document.body);
      ['wheel', 'touchstart', 'keydown', 'mousedown'].forEach(e => window.addEventListener(e, userAbort, { passive: true }));
      attempt();
    });
  }

  /** Scroll to an anchor, waiting briefly for it to be rendered (e.g. menu sections from API). */
  private scrollToFragment(id: string): void {
    this.zone.runOutsideAngular(() => {
      const started = performance.now();
      const tick = () => {
        const el = document.getElementById(id) ?? document.getElementsByName(id)[0];
        if (el) { el.scrollIntoView({ block: 'start' }); return; }
        if (performance.now() - started < RESTORE_TIMEOUT_MS) setTimeout(tick, 100);
        else window.scrollTo({ top: 0, left: 0 });
      };
      tick();
    });
  }

  private saveCurrent(): void {
    if (!this.currentKey || this.cancelRestore) return; // don't record intermediate positions mid-restore
    this.positions[this.currentKey] = { x: window.scrollX, y: window.scrollY };
  }

  private persist(): void {
    try {
      const keys = Object.keys(this.positions);
      if (keys.length > MAX_ENTRIES) keys.slice(0, keys.length - MAX_ENTRIES).forEach(k => delete this.positions[k]);
      sessionStorage.setItem(STORAGE_KEY, JSON.stringify(this.positions));
    } catch { /* storage unavailable (private mode / quota) — in-memory still works */ }
  }

  private load(): Record<string, ScrollPos> {
    try { return JSON.parse(sessionStorage.getItem(STORAGE_KEY) ?? '{}') ?? {}; } catch { return {}; }
  }

  private newKey(): string {
    return Date.now().toString(36) + Math.random().toString(36).slice(2, 8);
  }
}
