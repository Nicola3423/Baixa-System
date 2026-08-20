import { Injectable, computed, signal } from '@angular/core';

const TOKEN_KEY = 'korpo.access_token';

@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly accessToken = signal<string | null>(sessionStorage.getItem(TOKEN_KEY));
  readonly isAuthenticated = computed(() => this.isTokenUsable(this.accessToken()));

  token(): string | null {
    const value = this.accessToken();
    return this.isTokenUsable(value) ? value : null;
  }

  login(rawToken: string): boolean {
    const token = rawToken.replace(/^Bearer\s+/i, '').trim();
    if (!this.isTokenUsable(token)) {
      return false;
    }

    sessionStorage.setItem(TOKEN_KEY, token);
    this.accessToken.set(token);
    return true;
  }

  logout(): void {
    sessionStorage.removeItem(TOKEN_KEY);
    this.accessToken.set(null);
  }

  private isTokenUsable(token: string | null): boolean {
    if (!token) {
      return false;
    }

    try {
      const payloadPart = token.split('.')[1];
      if (!payloadPart) {
        return false;
      }
      const base64 = payloadPart.replace(/-/g, '+').replace(/_/g, '/');
      const normalized = base64.padEnd(Math.ceil(base64.length / 4) * 4, '=');
      const payload = JSON.parse(atob(normalized)) as { exp?: number };
      return typeof payload.exp === 'number' && payload.exp * 1000 > Date.now();
    } catch {
      return false;
    }
  }
}
