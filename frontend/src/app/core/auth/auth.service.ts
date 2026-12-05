import { HttpClient, HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import { computed, inject, Injectable, signal } from '@angular/core';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { environment } from '../../../environments/environment';
import { LoginRequest, LoginResponse, TwoFactorChallenge, UserProfile } from './auth.models';

/** Left over from when the token was kept in localStorage; removed on start. */
const LEGACY_STORAGE_KEY = 'valupro.session';

/** Refresh and sign-out must carry this header (the API's CSRF check). */
const CSRF = new HttpHeaders({ 'X-Requested-With': 'ValuPro' });

interface Session {
  token: string;
  expiresAt: string;
  user: UserProfile;
}

/**
 * Holds the signed-in session in memory only. The short-lived access token is renewed from an HttpOnly refresh
 * cookie the page can't read: on start (so a reload stays signed in), shortly before it expires, and when the API
 * answers 401. Nothing about the session is written to localStorage, so a script injected into the page has no
 * long-lived token to steal.
 */
@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly base = `${environment.apiUrl}/api/auth`;
  private readonly session = signal<Session | null>(null);
  private refreshing: Promise<boolean> | null = null;
  private timer: ReturnType<typeof setTimeout> | undefined;
  /** Tells other open tabs when this one signs out. */
  private readonly channel = typeof BroadcastChannel === 'undefined' ? null : new BroadcastChannel('valupro.auth');

  readonly user = computed(() => this.session()?.user ?? null);
  readonly isAuthenticated = computed(() => this.session() !== null);
  readonly token = computed(() => this.session()?.token ?? null);

  constructor() {
    this.channel?.addEventListener('message', (e) => {
      if (e.data === 'signed-out' && this.session()) this.end(true);
    });
  }

  hasPermission(permission: string): boolean {
    return this.user()?.permissions.includes(permission) ?? false;
  }

  /** At app start: resume the session from the refresh cookie, if there is one. */
  async restore(): Promise<void> {
    try {
      localStorage.removeItem(LEGACY_STORAGE_KEY);
    } catch {
      /* storage unavailable */
    }
    await this.refresh();
  }

  /** Password step. Returns a challenge when the account uses two-factor sign-in; otherwise the user is signed in. */
  async login(request: LoginRequest): Promise<string | null> {
    const res = await firstValueFrom(this.http.post<LoginResponse | TwoFactorChallenge>(`${this.base}/login`, request));
    if ('twoFactorRequired' in res) return res.challenge;
    this.apply(res);
    return null;
  }

  /** Second step: a code from the authenticator app, or a recovery code. */
  async loginTwoFactor(challenge: string, code: string): Promise<void> {
    this.apply(await firstValueFrom(this.http.post<LoginResponse>(`${this.base}/login/two-factor`, { challenge, code })));
  }

  /**
   * Swaps the refresh cookie for a new access token. Concurrent callers share one request. False when there is no
   * session to resume (the user is then signed out here) or the server can't be reached.
   */
  refresh(): Promise<boolean> {
    this.refreshing ??= (async () => {
      try {
        this.apply(await firstValueFrom(this.http.post<LoginResponse>(`${this.base}/refresh`, null, { headers: CSRF })));
        return true;
      } catch (e) {
        if (e instanceof HttpErrorResponse && (e.status === 401 || e.status === 400)) this.clear();
        return false;
      } finally {
        this.refreshing = null;
      }
    })();
    return this.refreshing;
  }

  /** Changes the user's own password; other devices are signed out and this one gets a new session. */
  async changePassword(currentPassword: string, newPassword: string): Promise<void> {
    this.apply(await firstValueFrom(this.http.post<LoginResponse>(`${this.base}/change-password`, { currentPassword, newPassword })));
  }

  async forgotPassword(email: string): Promise<void> {
    await firstValueFrom(this.http.post(`${this.base}/forgot-password`, { email }));
  }

  async resetPassword(email: string, token: string, newPassword: string): Promise<void> {
    await firstValueFrom(this.http.post(`${this.base}/reset-password`, { email, token, newPassword }));
  }

  /** Re-reads roles and permissions, e.g. after an admin edits the permission matrix. */
  async refreshProfile(): Promise<void> {
    const current = this.session();
    if (!current) return;
    try {
      const user = await firstValueFrom(this.http.get<UserProfile>(`${this.base}/me`));
      this.session.set({ ...current, user });
    } catch {
      /* a 401 is handled by the interceptor; other errors keep the cached profile */
    }
  }

  /** Uses a session the API returned after a change to the account (e.g. two-factor turned on). */
  apply(res: LoginResponse): void {
    this.session.set({ token: res.accessToken, expiresAt: res.expiresAt, user: res.user });
    this.schedule(res.expiresAt);
  }

  /** Signs out here and on the server, and tells other tabs. */
  logout(): void {
    void firstValueFrom(this.http.post(`${this.base}/logout`, null, { headers: CSRF })).catch(() => undefined);
    this.channel?.postMessage('signed-out');
    this.end(false);
  }

  /** The session ended on the server (expired, revoked, password changed elsewhere): back to sign-in. */
  expired(): void {
    if (!this.session()) return;
    this.end(true);
  }

  private end(keepPlace: boolean): void {
    this.clear();
    const returnUrl = this.router.url;
    void this.router.navigate(['/login'], keepPlace && returnUrl && !returnUrl.startsWith('/login') ? { queryParams: { returnUrl } } : {});
  }

  private clear(): void {
    clearTimeout(this.timer);
    this.session.set(null);
  }

  /** Renew a minute before the access token runs out, so an idle-but-open page doesn't hit a 401 first. */
  private schedule(expiresAt: string): void {
    clearTimeout(this.timer);
    const wait = Math.max(10_000, new Date(expiresAt).getTime() - Date.now() - 60_000);
    this.timer = setTimeout(() => void this.refresh(), Math.min(wait, 2_147_000_000));
  }
}
