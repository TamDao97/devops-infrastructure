import { inject, Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { AuthResponse, LoginRequest, RegisterRequest, User } from './models';
import { ConfigService } from './config.service';
import { SessionStore } from './session.store';

@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  private readonly config = inject(ConfigService);
  private readonly store = inject(SessionStore);

  login(request: LoginRequest): Promise<AuthResponse> {
    return firstValueFrom(
      this.http.post<AuthResponse>(`${this.config.apiBaseUrl}/api/auth/login`, request)
    );
  }

  register(request: RegisterRequest): Promise<AuthResponse> {
    return firstValueFrom(
      this.http.post<AuthResponse>(`${this.config.apiBaseUrl}/api/auth/register`, request)
    );
  }

  async refreshProfile(): Promise<User> {
    const user = await firstValueFrom(
      this.http.get<User>(`${this.config.apiBaseUrl}/api/auth/me`)
    );
    this.store.setUser(user);
    return user;
  }

  logout(): void {
    this.store.clear();
  }
}
