import { TestBed } from '@angular/core/testing';
import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter, Router, UrlTree, ActivatedRouteSnapshot, RouterStateSnapshot } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { AuthService } from './core/auth/auth.service';
import { authInterceptor } from './core/auth/auth.interceptor';
import { LoginResponse, UserProfile } from './core/auth/auth.models';
import { permissionGuard, authGuard, portalGuard, staffGuard, passwordChangedGuard } from './core/auth/auth.guards';
import { NAVIGATION } from './layout/navigation';

const profile = (permissions: string[], extra: Partial<UserProfile> = {}): UserProfile => ({
  id: '1', email: 'a@x.in', fullName: 'A B', registrationNo: null, tenantId: 't', tenantName: 'Firm', roles: [], permissions,
  mustChangePassword: false, bank: null, twoFactorEnabled: false, mustSetUpTwoFactor: false, ...extra,
});

const session = (user: UserProfile, token = 't'): LoginResponse => ({
  accessToken: token, expiresAt: new Date(Date.now() + 15 * 60_000).toISOString(), user,
});

describe('auth guards', () => {
  const state = { url: '/clients' } as RouterStateSnapshot;
  const route = (permission?: string) => ({ data: { permission } }) as unknown as ActivatedRouteSnapshot;

  function setup(permissions: string[] | null, extra: Partial<UserProfile> = {}) {
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideHttpClient()] });
    if (permissions) TestBed.inject(AuthService).apply(session(profile(permissions, extra)));
    return TestBed.inject(Router);
  }

  it('sends signed-out users to login with a return URL', () => {
    const router = setup(null);
    const result = TestBed.runInInjectionContext(() => authGuard(route(), state)) as UrlTree;
    expect(router.serializeUrl(result)).toBe('/login?returnUrl=%2Fclients');
  });

  it('allows a module when the role holds its permission', () => {
    setup(['clients.view']);
    expect(TestBed.runInInjectionContext(() => permissionGuard(route('clients.view'), state))).toBe(true);
  });

  it('blocks a module the role lacks', () => {
    const router = setup(['clients.view']);
    const result = TestBed.runInInjectionContext(() => permissionGuard(route('billing.view'), state)) as UrlTree;
    expect(router.serializeUrl(result)).toBe('/forbidden');
  });

  const sbi = { bankId: 'b1', bankName: 'State Bank of India', shortCode: 'SBI', brandColor: '#2453A6', branchId: null, branchName: null };

  it('keeps bank staff in the bank portal', () => {
    const router = setup(['portal.use'], { bank: sbi });
    expect(router.serializeUrl(TestBed.runInInjectionContext(() => staffGuard(route(), state)) as UrlTree)).toBe('/portal');
    expect(TestBed.runInInjectionContext(() => portalGuard(route(), state))).toBe(true);
  });

  it('keeps office staff out of the bank portal', () => {
    const router = setup(['clients.view'], { bank: null });
    expect(TestBed.runInInjectionContext(() => staffGuard(route(), state))).toBe(true);
    expect(router.serializeUrl(TestBed.runInInjectionContext(() => portalGuard(route(), state)) as UrlTree)).toBe('/');
  });

  it('sends bank staff with a temporary password to the portal password page', () => {
    const router = setup(['portal.use'], { bank: sbi, mustChangePassword: true });
    const result = TestBed.runInInjectionContext(() => passwordChangedGuard(route(), state)) as UrlTree;
    expect(router.serializeUrl(result)).toBe('/portal/change-password');
  });

  it('sends an admin without two-factor sign-in to set it up', () => {
    const router = setup([], { roles: ['Admin'], mustSetUpTwoFactor: true });
    const result = TestBed.runInInjectionContext(() => passwordChangedGuard(route(), state)) as UrlTree;
    expect(router.serializeUrl(result)).toBe('/account/security');
  });

  it('never keeps the session in localStorage', () => {
    localStorage.setItem('valupro.session', '{"token":"old"}');
    setup(['clients.view']);
    void TestBed.inject(AuthService).restore();
    expect(localStorage.getItem('valupro.session')).toBeNull();
    expect(JSON.stringify(localStorage)).not.toContain('"t"');
  });
});

describe('auth interceptor', () => {
  function setup() {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideHttpClient(withInterceptors([authInterceptor])), provideHttpClientTesting()],
    });
    const auth = TestBed.inject(AuthService);
    auth.apply(session(profile(['clients.view']), 'old-token'));
    return { auth, http: TestBed.inject(HttpClient), ctl: TestBed.inject(HttpTestingController) };
  }

  it('renews the token once on a 401 and retries', async () => {
    const { auth, http, ctl } = setup();
    const call = firstValueFrom(http.get<{ ok: boolean }>('/api/clients'));

    const first = ctl.expectOne('/api/clients');
    expect(first.request.headers.get('Authorization')).toBe('Bearer old-token');
    first.flush(null, { status: 401, statusText: 'Unauthorized' });

    const refresh = ctl.expectOne('/api/auth/refresh');
    expect(refresh.request.headers.get('X-Requested-With')).toBe('ValuPro');
    refresh.flush(session(profile(['clients.view']), 'new-token'));
    await new Promise((r) => setTimeout(r));

    const retry = ctl.expectOne('/api/clients');
    expect(retry.request.headers.get('Authorization')).toBe('Bearer new-token');
    retry.flush({ ok: true });

    expect(await call).toEqual({ ok: true });
    expect(auth.token()).toBe('new-token');
  });

  it('signs out when the session cannot be renewed', async () => {
    const { auth, http, ctl } = setup();
    const call = firstValueFrom(http.get('/api/clients')).catch((e) => e);

    ctl.expectOne('/api/clients').flush(null, { status: 401, statusText: 'Unauthorized' });
    ctl.expectOne('/api/auth/refresh').flush(null, { status: 401, statusText: 'Unauthorized' });

    expect((await call).status).toBe(401);
    expect(auth.isAuthenticated()).toBe(false);
  });
});

describe('navigation', () => {
  it('lists the 16 prototype modules plus Bank Requests, with unique paths', () => {
    const paths = NAVIGATION.flatMap((g) => g.items).map((i) => i.path);
    expect(paths.length).toBe(17);
    expect(new Set(paths).size).toBe(17);
  });
});
