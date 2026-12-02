import { inject, Injectable, signal } from '@angular/core';
import { ApiService } from './api.service';

@Injectable({ providedIn: 'root' })
export class NotificationState {
  private readonly api = inject(ApiService);

  readonly unread = signal(0);

  async refreshUnread(): Promise<void> {
    try {
      const result = await this.api.getUnreadCount();
      this.unread.set(result.unread);
    } catch {
      // The shell should not fail because the notification badge is unavailable.
    }
  }
}
