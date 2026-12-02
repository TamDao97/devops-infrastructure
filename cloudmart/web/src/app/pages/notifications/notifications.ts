import { Component, computed, inject, OnInit, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApiService } from '../../core/api.service';
import { ConfigService } from '../../core/config.service';
import { errorMessage } from '../../core/error-utils';
import { Notification } from '../../core/models';
import { NotificationState } from '../../core/notification-state.service';
import { ToastService } from '../../core/toast.service';
import { Icon } from '../../shared/icon';

@Component({
  selector: 'app-notifications-page',
  imports: [RouterLink, Icon],
  templateUrl: './notifications.html',
  styleUrl: './notifications.css'
})
export class NotificationsPage implements OnInit {
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);
  private readonly state = inject(NotificationState);

  readonly config = inject(ConfigService);
  readonly items = signal<Notification[]>([]);
  readonly total = signal(0);
  readonly unread = signal(0);
  readonly page = signal(1);
  readonly loading = signal(true);
  readonly error = signal('');
  readonly marking = signal<string | null>(null);

  readonly pageSize = 15;
  readonly totalPages = computed(() => Math.max(1, Math.ceil(this.total() / this.pageSize)));
  readonly rangeStart = computed(() =>
    this.total() === 0 ? 0 : (this.page() - 1) * this.pageSize + 1
  );
  readonly rangeEnd = computed(() => Math.min(this.total(), this.page() * this.pageSize));

  ngOnInit(): void {
    void this.load();
  }

  setPage(page: number): void {
    if (page < 1 || page > this.totalPages()) {
      return;
    }

    this.page.set(page);
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set('');

    try {
      const result = await this.api.getNotifications(this.page(), this.pageSize);
      this.items.set(result.items);
      this.total.set(result.total);
      this.unread.set(result.unread);
      this.page.set(result.page);
      this.state.unread.set(result.unread);
    } catch (error) {
      this.error.set(errorMessage(error));
      this.items.set([]);
      this.total.set(0);
    } finally {
      this.loading.set(false);
    }
  }

  async markRead(item: Notification): Promise<void> {
    if (item.readAt || this.marking()) {
      return;
    }

    this.marking.set(item.id);

    try {
      const updated = await this.api.markNotificationRead(item.id);
      this.items.update((items) =>
        items.map((current) => (current.id === updated.id ? updated : current))
      );
      const nextUnread = Math.max(0, this.unread() - 1);
      this.unread.set(nextUnread);
      this.state.unread.set(nextUnread);
      this.toast.success('Đã đánh dấu thông báo là đã đọc.');
    } catch (error) {
      this.toast.error(errorMessage(error));
    } finally {
      this.marking.set(null);
    }
  }

  relativeTime(value: string | null): string {
    if (!value) {
      return '';
    }

    const diffSeconds = Math.max(0, Math.floor((Date.now() - new Date(value).getTime()) / 1000));

    if (diffSeconds < 60) {
      return 'vừa xong';
    }

    const minutes = Math.floor(diffSeconds / 60);
    if (minutes < 60) {
      return `${minutes} phút trước`;
    }

    const hours = Math.floor(minutes / 60);
    if (hours < 24) {
      return `${hours} giờ trước`;
    }

    const days = Math.floor(hours / 24);
    if (days < 30) {
      return `${days} ngày trước`;
    }

    return new Date(value).toLocaleDateString('vi-VN');
  }
}
