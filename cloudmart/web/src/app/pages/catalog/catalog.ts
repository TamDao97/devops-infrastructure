import { Component, computed, inject, OnInit, signal } from '@angular/core';
import { CurrencyPipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { ApiService } from '../../core/api.service';
import { errorMessage } from '../../core/error-utils';
import { CategoryCount, Product } from '../../core/models';
import { ToastService } from '../../core/toast.service';
import { Icon } from '../../shared/icon';

type QueryMode = 'optimized' | 'naive';

@Component({
  selector: 'app-catalog-page',
  imports: [FormsModule, RouterLink, CurrencyPipe, Icon],
  templateUrl: './catalog.html',
  styleUrl: './catalog.css'
})
export class CatalogPage implements OnInit {
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);

  readonly products = signal<Product[]>([]);
  readonly categories = signal<CategoryCount[]>([]);
  readonly loading = signal(true);
  readonly total = signal(0);
  readonly page = signal(1);
  readonly totalPages = computed(() => Math.max(1, Math.ceil(this.total() / this.pageSize)));
  readonly rangeStart = computed(() =>
    this.total() === 0 ? 0 : (this.page() - 1) * this.pageSize + 1
  );
  readonly rangeEnd = computed(() => Math.min(this.total(), this.page() * this.pageSize));
  readonly tookMs = signal(0);
  readonly indexHint = signal('');
  readonly resultMode = signal('text');
  readonly error = signal('');
  readonly buying = signal<string | null>(null);

  readonly pageSize = 12;
  readonly quantities: Record<string, number> = {};

  search = '';
  category = '';
  sort = 'newest';
  mode: QueryMode = 'optimized';
  minPrice: number | null = null;
  maxPrice: number | null = null;

  ngOnInit(): void {
    void Promise.all([this.loadCategories(), this.load()]);
  }

  applyFilters(): void {
    this.page.set(1);
    void this.load();
  }

  setMode(mode: QueryMode): void {
    this.mode = mode;
    this.applyFilters();
  }

  clearFilters(): void {
    this.search = '';
    this.category = '';
    this.sort = 'newest';
    this.minPrice = null;
    this.maxPrice = null;
    this.page.set(1);
    void this.load();
  }

  setPage(page: number): void {
    if (page < 1 || page > this.totalPages()) {
      return;
    }

    this.page.set(page);
    void this.load();
    window.scrollTo({ top: 0, behavior: 'smooth' });
  }

  quantityOptions(product: Product): number[] {
    const max = Math.min(product.stock, 10);
    return max > 0 ? Array.from({ length: max }, (_, index) => index + 1) : [1];
  }

  async buy(product: Product): Promise<void> {
    if (product.stock <= 0 || this.buying()) {
      return;
    }

    const quantity = Math.min(
      Math.max(this.quantities[product.id] ?? 1, 1),
      Math.min(product.stock, 10)
    );

    this.buying.set(product.id);

    try {
      const result = await this.api.createOrder(
        product.id,
        quantity,
        this.newIdempotencyKey()
      );

      if (result.created) {
        this.toast.success(
          `Đã tạo đơn ${result.order.id.slice(-6).toUpperCase()} · ${result.order.status} · ${quantity} × ${product.name}`
        );
      } else {
        this.toast.info(
          `Idempotency replay: đơn ${result.order.id.slice(-6).toUpperCase()} đã tồn tại, không trừ kho lần hai.`
        );
      }

      await this.load();
    } catch (error) {
      this.toast.error(errorMessage(error));
    } finally {
      this.buying.set(null);
    }
  }

  private async load(): Promise<void> {
    this.loading.set(true);
    this.error.set('');

    try {
      const result = await this.api.getProducts({
        search: this.search.trim() || undefined,
        category: this.category || undefined,
        minPrice: this.minPrice ?? undefined,
        maxPrice: this.maxPrice ?? undefined,
        sort: this.sort,
        page: this.page(),
        pageSize: this.pageSize,
        mode: this.mode
      });

      this.products.set(result.items);
      this.total.set(result.total);
      this.page.set(result.page);
      this.tookMs.set(result.tookMs);
      this.indexHint.set(result.indexHint);
      this.resultMode.set(result.mode);

      for (const product of result.items) {
        this.quantities[product.id] ??= 1;
      }
    } catch (error) {
      this.error.set(errorMessage(error));
      this.products.set([]);
      this.total.set(0);
    } finally {
      this.loading.set(false);
    }
  }

  private async loadCategories(): Promise<void> {
    try {
      this.categories.set(await this.api.getCategories());
    } catch {
      // Category filter is optional; the catalog must still render.
    }
  }

  private newIdempotencyKey(): string {
    try {
      return crypto.randomUUID();
    } catch {
      return `lab-${Date.now()}-${Math.random().toString(36).slice(2, 10)}`;
    }
  }
}
