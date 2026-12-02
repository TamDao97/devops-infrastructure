import { Component, computed, inject, OnInit, signal } from '@angular/core';
import { CurrencyPipe, DatePipe } from '@angular/common';
import { RouterLink } from '@angular/router';
import { ApiService } from '../../core/api.service';
import { ConfigService } from '../../core/config.service';
import { errorMessage } from '../../core/error-utils';
import { Order, OrderStats } from '../../core/models';
import { SessionStore } from '../../core/session.store';
import { ToastService } from '../../core/toast.service';
import { Icon } from '../../shared/icon';

type OrderView = 'mine' | 'all';

@Component({
  selector: 'app-orders-page',
  imports: [RouterLink, CurrencyPipe, DatePipe, Icon],
  templateUrl: './orders.html',
  styleUrl: './orders.css'
})
export class OrdersPage implements OnInit {
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);

  readonly session = inject(SessionStore);
  readonly config = inject(ConfigService);

  readonly view = signal<OrderView>('mine');
  readonly orders = signal<Order[]>([]);
  readonly total = signal(0);
  readonly page = signal(1);
  readonly loading = signal(true);
  readonly error = signal('');
  readonly stats = signal<OrderStats | null>(null);
  readonly statsLoading = signal(false);
  readonly copying = signal<string | null>(null);

  readonly pageSize = 12;
  readonly totalPages = computed(() => Math.max(1, Math.ceil(this.total() / this.pageSize)));
  readonly rangeStart = computed(() =>
    this.total() === 0 ? 0 : (this.page() - 1) * this.pageSize + 1
  );
  readonly rangeEnd = computed(() => Math.min(this.total(), this.page() * this.pageSize));

  ngOnInit(): void {
    void this.load();
    if (this.session.isAdmin()) {
      void this.loadStats();
    }
  }

  setView(view: OrderView): void {
    if (view === 'all' && !this.session.isAdmin()) {
      return;
    }

    this.view.set(view);
    this.page.set(1);
    void this.load();
  }

  setPage(page: number): void {
    if (page < 1 || page > this.totalPages()) {
      return;
    }

    this.page.set(page);
    void this.load();
  }

  reload(): void {
    void this.load();
    if (this.session.isAdmin()) {
      void this.loadStats();
    }
  }

  statusClass(status: string): string {
    const normalized = status.toLowerCase();

    if (normalized === 'confirmed' || normalized === 'paid') {
      return 'badge-success';
    }

    if (normalized === 'pending' || normalized === 'processing') {
      return 'badge-warning';
    }

    if (normalized === 'cancelled' || normalized === 'failed' || normalized === 'refunded') {
      return 'badge-danger';
    }

    return 'badge-info';
  }

  async copyTrace(order: Order): Promise<void> {
    if (!order.traceId) {
      return;
    }

    this.copying.set(order.id);

    try {
      await navigator.clipboard.writeText(order.traceId);
      this.toast.success('Đã copy trace id. Dán vào Tempo/Grafana để điều tra.');
    } catch {
      this.toast.error('Clipboard bị chặn. Mở DevTools Network và đọc header X-Trace-Id.');
    } finally {
      this.copying.set(null);
    }
  }

  private async load(): Promise<void> {
    this.loading.set(true);
    this.error.set('');

    try {
      const result =
        this.view() === 'all'
          ? await this.api.getAdminOrders(this.page(), this.pageSize)
          : await this.api.getOrders(this.page(), this.pageSize);

      this.orders.set(result.items);
      this.total.set(result.total);
      this.page.set(result.page);
    } catch (error) {
      this.error.set(errorMessage(error));
      this.orders.set([]);
      this.total.set(0);
    } finally {
      this.loading.set(false);
    }
  }

  private async loadStats(): Promise<void> {
    this.statsLoading.set(true);

    try {
      this.stats.set(await this.api.getAdminStats());
    } catch {
      // Stats are supplementary; the order list remains usable.
    } finally {
      this.statsLoading.set(false);
    }
  }
}
