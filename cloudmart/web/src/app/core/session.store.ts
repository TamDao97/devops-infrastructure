import { computed, Injectable, signal } from '@angular/core';
import { AuthResponse, User } from './models';

const STORAGE_KEY = 'cloudmart.session';

@Injectable({ providedIn: 'root' })
export class SessionStore {
  private readonly state = signal<AuthResponse | null>(this.read());

  readonly session = this.state.asReadonly();
  readonly user = computed<User | null>(() => this.state()?.user ?? null);
  readonly token = computed(() => this.state()?.accessToken ?? null);
  readonly isAuthenticated = computed(() => Boolean(this.state()?.accessToken));
  readonly isAdmin = computed(() => this.state()?.user?.role === 'Admin');

  set(session: AuthResponse): void {
    this.state.set(session);
    localStorage.setItem(STORAGE_KEY, JSON.stringify(session));
  }

  setUser(user: User): void {
    const current = this.state();
    if (!current) {
      return;
    }

    this.set({ ...current, user });
  }

  clear(): void {
    this.state.set(null);
    localStorage.removeItem(STORAGE_KEY);
  }

  private read(): AuthResponse | null {
    try {
      const raw = localStorage.getItem(STORAGE_KEY);
      return raw ? (JSON.parse(raw) as AuthResponse) : null;
    } catch {
      return null;
    }
  }
}
