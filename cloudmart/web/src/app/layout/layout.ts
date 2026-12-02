import { Component, computed, inject, OnDestroy, OnInit, signal } from '@angular/core';
import { Router, RouterLink, RouterLinkActive, RouterOutlet, NavigationEnd } from '@angular/router';
import { filter } from 'rxjs';
import { AuthService } from '../core/auth.service';
import { ConfigService } from '../core/config.service';
import { NotificationState } from '../core/notification-state.service';
import { SessionStore } from '../core/session.store';
import { ToastService } from '../core/toast.service';
import { Icon } from '../shared/icon';

interface PageMeta {
  section: string;
  title: string;
}

const PAGE_META: Record<string, PageMeta> = {
  '/catalog': { section: 'Shop', title: 'Product catalog' },
  '/orders': { section: 'Shop', title: 'Orders' },
  '/notifications': { section: 'Account', title: 'Notifications' },
  '/ops': { section: 'Operations', title: 'Ops & chaos lab' }
};

@Component({
  selector: 'app-layout',
  imports: [RouterOutlet, RouterLink, RouterLinkActive, Icon],
  templateUrl: './layout.html',
  styleUrl: './layout.css'
})
export class Layout implements OnInit, OnDestroy {
  readonly session = inject(SessionStore);
  readonly config = inject(ConfigService);
  readonly notifications = inject(NotificationState);

  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  readonly toastService = inject(ToastService);

  readonly navOpen = signal(false);
  readonly currentUrl = signal(this.router.url);

  readonly meta = computed<PageMeta>(() => {
    const path = this.currentUrl().split('?')[0];
    return PAGE_META[path] ?? { section: 'CloudMart', title: 'Workspace' };
  });

  readonly initials = computed(() => {
    const name = this.session.user()?.displayName?.trim() ?? '';
    if (!name) {
      return '?';
    }

    return name
      .split(/\s+/)
      .slice(0, 2)
      .map((part) => part[0]?.toUpperCase() ?? '')
      .join('');
  });

  private timer?: ReturnType<typeof setInterval>;

  constructor() {
    this.router.events
      .pipe(filter((event): event is NavigationEnd => event instanceof NavigationEnd))
      .subscribe((event) => {
        this.currentUrl.set(event.urlAfterRedirects);
        this.navOpen.set(false);
      });
  }

  ngOnInit(): void {
    void this.notifications.refreshUnread();
    this.timer = setInterval(() => void this.notifications.refreshUnread(), 30_000);
  }

  ngOnDestroy(): void {
    if (this.timer) {
      clearInterval(this.timer);
    }
  }

  toggleNav(): void {
    this.navOpen.update((open) => !open);
  }

  closeNav(): void {
    this.navOpen.set(false);
  }

  logout(): void {
    this.auth.logout();
    this.toastService.info('Đã đăng xuất.');
    void this.router.navigate(['/login']);
  }
}
