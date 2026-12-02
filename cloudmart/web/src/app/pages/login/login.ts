import { Component, inject, OnInit } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { AuthService } from '../../core/auth.service';
import { ConfigService } from '../../core/config.service';
import { errorMessage } from '../../core/error-utils';
import { NotificationState } from '../../core/notification-state.service';
import { SessionStore } from '../../core/session.store';
import { ToastService } from '../../core/toast.service';
import { Icon } from '../../shared/icon';

type AuthMode = 'login' | 'register';

@Component({
  selector: 'app-login-page',
  imports: [FormsModule, Icon],
  templateUrl: './login.html',
  styleUrl: './login.css'
})
export class LoginPage implements OnInit {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly notifications = inject(NotificationState);
  private readonly toast = inject(ToastService);

  readonly session = inject(SessionStore);
  readonly config = inject(ConfigService);

  mode: AuthMode = 'login';
  email = 'customer@cloudmart.local';
  password = 'Customer123!';
  displayName = '';
  showPassword = false;
  busy = false;
  error = '';

  ngOnInit(): void {
    if (this.session.isAuthenticated()) {
      void this.router.navigateByUrl('/catalog');
    }
  }

  setMode(mode: AuthMode): void {
    this.mode = mode;
    this.error = '';
  }

  useAccount(kind: 'admin' | 'customer'): void {
    this.mode = 'login';
    this.error = '';
    this.email = kind === 'admin' ? 'admin@cloudmart.local' : 'customer@cloudmart.local';
    this.password = kind === 'admin' ? 'Admin123!' : 'Customer123!';
  }

  async submit(): Promise<void> {
    if (this.busy) {
      return;
    }

    this.error = '';
    const email = this.email.trim().toLowerCase();

    if (!email || !this.password) {
      this.error = 'Nhập email và mật khẩu để tiếp tục.';
      return;
    }

    if (this.mode === 'register' && !this.displayName.trim()) {
      this.error = 'Nhập tên hiển thị cho tài khoản mới.';
      return;
    }

    this.busy = true;

    try {
      const response =
        this.mode === 'login'
          ? await this.auth.login({ email, password: this.password })
          : await this.auth.register({
              email,
              password: this.password,
              displayName: this.displayName.trim()
            });

      this.session.set(response);
      void this.notifications.refreshUnread();
      this.toast.success(
        this.mode === 'login'
          ? `Chào ${response.user.displayName}, phiên đăng nhập đã sẵn sàng.`
          : 'Tài khoản đã được tạo. Bạn đang đăng nhập.'
      );
      await this.router.navigateByUrl(this.returnUrl);
    } catch (error) {
      this.error = errorMessage(error);
    } finally {
      this.busy = false;
    }
  }

  private get returnUrl(): string {
    const requested = this.route.snapshot.queryParamMap.get('returnUrl');
    return requested && requested.startsWith('/') && !requested.startsWith('//')
      ? requested
      : '/catalog';
  }
}
