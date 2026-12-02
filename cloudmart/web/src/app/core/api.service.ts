import { inject, Injectable } from '@angular/core';
import { HttpClient, HttpHeaders, HttpParams } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import {
  CategoryCount,
  ChaosRequest,
  ChaosSnapshot,
  Notification,
  NotificationPage,
  Order,
  OrderPage,
  OrderStats,
  ProductPage,
  ProductQuery,
  QueryExplainResult
} from './models';
import { ConfigService } from './config.service';

export type ChaosServiceName = 'catalog' | 'orders' | 'payments' | 'notifications';

@Injectable({ providedIn: 'root' })
export class ApiService {
  private readonly http = inject(HttpClient);
  private readonly config = inject(ConfigService);

  getProducts(query: ProductQuery): Promise<ProductPage> {
    return firstValueFrom(
      this.http.get<ProductPage>(`${this.base}/api/products`, {
        params: this.toParams({
          search: query.search,
          category: query.category,
          minPrice: query.minPrice,
          maxPrice: query.maxPrice,
          sort: query.sort,
          page: query.page,
          pageSize: query.pageSize,
          mode: query.mode
        })
      })
    );
  }

  getCategories(): Promise<CategoryCount[]> {
    return firstValueFrom(
      this.http.get<CategoryCount[]>(`${this.base}/api/products/categories`)
    );
  }

  explain(query: ProductQuery): Promise<QueryExplainResult> {
    return firstValueFrom(
      this.http.get<QueryExplainResult>(`${this.base}/api/products/lab/explain`, {
        params: this.toParams({
          search: query.search,
          category: query.category,
          minPrice: query.minPrice,
          maxPrice: query.maxPrice,
          sort: query.sort,
          page: query.page,
          pageSize: query.pageSize,
          mode: query.mode
        })
      })
    );
  }

  async createOrder(
    productId: string,
    quantity: number,
    idempotencyKey: string
  ): Promise<{ order: Order; created: boolean }> {
    const response = await firstValueFrom(
      this.http.post<Order>(
        `${this.base}/api/orders`,
        { productId, quantity },
        {
          headers: new HttpHeaders({ 'Idempotency-Key': idempotencyKey }),
          observe: 'response'
        }
      )
    );

    return { order: response.body as Order, created: response.status === 201 };
  }

  getOrders(page = 1, pageSize = 20): Promise<OrderPage> {
    return firstValueFrom(
      this.http.get<OrderPage>(`${this.base}/api/orders`, {
        params: this.toParams({ page, pageSize })
      })
    );
  }

  getAdminOrders(page = 1, pageSize = 20): Promise<OrderPage> {
    return firstValueFrom(
      this.http.get<OrderPage>(`${this.base}/api/orders/admin/all`, {
        params: this.toParams({ page, pageSize })
      })
    );
  }

  getAdminStats(): Promise<OrderStats> {
    return firstValueFrom(
      this.http.get<OrderStats>(`${this.base}/api/orders/admin/stats`)
    );
  }

  getNotifications(page = 1, pageSize = 20): Promise<NotificationPage> {
    return firstValueFrom(
      this.http.get<NotificationPage>(`${this.base}/api/notifications`, {
        params: this.toParams({ page, pageSize })
      })
    );
  }

  getUnreadCount(): Promise<{ unread: number }> {
    return firstValueFrom(
      this.http.get<{ unread: number }>(`${this.base}/api/notifications/unread-count`)
    );
  }

  markNotificationRead(id: string): Promise<Notification> {
    return firstValueFrom(
      this.http.post<Notification>(`${this.base}/api/notifications/${id}/read`, {})
    );
  }

  getChaos(service: ChaosServiceName): Promise<ChaosSnapshot> {
    return firstValueFrom(
      this.http.get<ChaosSnapshot>(`${this.base}/api/ops/${service}/chaos`)
    );
  }

  setChaos(service: ChaosServiceName, request: ChaosRequest): Promise<ChaosSnapshot> {
    return firstValueFrom(
      this.http.post<ChaosSnapshot>(`${this.base}/api/ops/${service}/chaos`, request)
    );
  }

  resetChaos(service: ChaosServiceName): Promise<ChaosSnapshot> {
    return firstValueFrom(
      this.http.delete<ChaosSnapshot>(`${this.base}/api/ops/${service}/chaos`)
    );
  }

  private get base(): string {
    return this.config.apiBaseUrl;
  }

  private toParams(
    values: Record<string, string | number | boolean | null | undefined>
  ): HttpParams {
    let params = new HttpParams();

    for (const [key, value] of Object.entries(values)) {
      if (value === null || value === undefined || value === '') {
        continue;
      }

      params = params.set(key, String(value));
    }

    return params;
  }
}
