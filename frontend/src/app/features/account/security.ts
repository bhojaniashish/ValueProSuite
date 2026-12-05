import { HttpClient } from '@angular/common/http';
import { Component, computed, inject, OnInit, signal } from '@angular/core';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { environment } from '../../../environments/environment';
import { toProblem } from '../../core/api/problem';
import { LoginResponse } from '../../core/auth/auth.models';
import { AuthService } from '../../core/auth/auth.service';
import { ToastService } from '../../core/ui/toast';

interface TwoFactorStatus { enabled: boolean; required: boolean; recoveryCodesLeft: number }
interface TwoFactorSetup { sharedKey: string; authenticatorUri: string; qrCodeDataUri: string }

type Step = 'status' | 'scan' | 'codes';

/**
 * Two-factor sign-in with an authenticator app (Google Authenticator, Microsoft Authenticator and the like).
 * Optional for everyone; admins must have it on before they can use anything else.
 */
@Component({
  selector: 'vp-security',
  template: `
    <div class="wrap">
      @if (forced() && !status()?.enabled) {
        <div class="card banner"><i class="fa-solid fa-shield-halved"></i>
          <div><b>Set up two-factor sign-in to continue</b>
            <span class="small block">Admin accounts can change everything in ValuPro, so they need a code from your phone as well as the password.</span></div>
        </div>
      }

      <section class="card sec">
        <div class="sec-head">
          <h3><i class="fa-solid fa-mobile-screen-button"></i> Two-factor sign-in</h3>
          @if (status(); as s) {
            @if (s.enabled) { <span class="badge b-ok">On</span> } @else { <span class="badge b-gray">Off</span> }
          }
        </div>

        <div class="sec-body">
          @if (error()) { <div class="alert-inline danger"><i class="fa-solid fa-circle-exclamation"></i> {{ error() }}</div> }

          @switch (step()) {
            @case ('status') {
              @if (status(); as s) {
                @if (!s.enabled) {
                  <p class="m0">When you sign in, ValuPro also asks for a 6-digit code from an authenticator app on your phone, so a stolen
                    password alone can't open your account.</p>
                  <ol class="small muted m0 how">
                    <li>Install an authenticator app (Google Authenticator, Microsoft Authenticator, or any TOTP app).</li>
                    <li>Scan the QR code shown on the next step.</li>
                    <li>Type the code the app shows, and save your recovery codes.</li>
                  </ol>
                  <div class="row">
                    <button class="btn btn-pri" type="button" (click)="start()" [disabled]="busy()">
                      <i class="fa-solid" [class]="busy() ? 'fa-spinner fa-spin' : 'fa-qrcode'"></i> Set up two-factor sign-in
                    </button>
                  </div>
                } @else {
                  <dl class="kv">
                    <dt>Authenticator app</dt><dd>Linked</dd>
                    <dt>Recovery codes</dt>
                    <dd [class.warn]="s.recoveryCodesLeft <= 2">{{ s.recoveryCodesLeft }} unused
                      @if (s.recoveryCodesLeft <= 2) { <span class="small block">Running low: make new ones.</span> }</dd>
                  </dl>

                  <form class="inline" (submit)="$event.preventDefault(); newCodes()">
                    <div class="fld" [class.invalid]="field() === 'code'">
                      <label for="rc">New recovery codes</label>
                      <input id="rc" inputmode="numeric" maxlength="6" autocomplete="one-time-code" placeholder="Code from your app"
                        [value]="code()" (input)="code.set($any($event.target).value)" />
                      <span class="hint">The old codes stop working.</span>
                    </div>
                    <button class="btn btn-soft" type="submit" [disabled]="busy() || !code()"><i class="fa-solid fa-key"></i> Make new codes</button>
                  </form>

                  @if (!s.required) {
                    <form class="inline" (submit)="$event.preventDefault(); turnOff()">
                      <div class="fld" [class.invalid]="field() === 'password'">
                        <label for="pw">Turn off</label>
                        <input id="pw" type="password" autocomplete="current-password" placeholder="Your password"
                          [value]="password()" (input)="password.set($any($event.target).value)" />
                        <span class="hint">Sign-in goes back to the password only. Other devices are signed out.</span>
                      </div>
                      <button class="btn btn-ghost danger-text" type="submit" [disabled]="busy() || !password()"><i class="fa-solid fa-power-off"></i> Turn off</button>
                    </form>
                  } @else {
                    <p class="small muted m0"><i class="fa-solid fa-circle-info"></i> Admin accounts must keep two-factor sign-in on. Lost your phone?
                      Use a recovery code to sign in, or ask another admin to reset it from Users.</p>
                  }
                }
              } @else {
                <div class="muted"><i class="fa-solid fa-spinner fa-spin"></i> Loading…</div>
              }
            }

            @case ('scan') {
              @if (setup(); as x) {
                <div class="scan">
                  <img [src]="x.qrCodeDataUri" width="200" height="200" alt="QR code to add ValuPro to your authenticator app" />
                  <div class="grow">
                    <p class="m0"><b>1.</b> In your authenticator app, add an account and scan this code.</p>
                    <p class="small muted">Can't scan? Choose "enter a setup key" and type:</p>
                    <code class="key">{{ x.sharedKey }}</code>
                    <form class="enter" (submit)="$event.preventDefault(); enable()">
                      <div class="fld" [class.invalid]="field() === 'code'">
                        <label for="code"><b>2.</b> Type the 6-digit code it shows</label>
                        <input id="code" inputmode="numeric" maxlength="6" autocomplete="one-time-code" placeholder="123456"
                          [value]="code()" (input)="code.set($any($event.target).value)" />
                      </div>
                      <div class="row">
                        <button class="btn btn-ghost" type="button" (click)="cancel()">Cancel</button>
                        <button class="btn btn-pri" type="submit" [disabled]="busy() || code().length < 6">
                          <i class="fa-solid" [class]="busy() ? 'fa-spinner fa-spin' : 'fa-check'"></i> Turn on
                        </button>
                      </div>
                    </form>
                  </div>
                </div>
              }
            }

            @case ('codes') {
              <div class="ok"><i class="fa-solid fa-circle-check"></i>
                <span>Save these recovery codes somewhere safe (a password manager, or printed and locked away). If you lose your phone,
                  each one lets you sign in once. They won't be shown again.</span></div>
              <ul class="codes">
                @for (c of codes(); track c) { <li><code>{{ c }}</code></li> }
              </ul>
              <div class="row">
                <button class="btn btn-soft" type="button" (click)="copy()"><i class="fa-regular fa-copy"></i> Copy</button>
                <button class="btn btn-soft" type="button" (click)="download()"><i class="fa-solid fa-download"></i> Download</button>
                <span class="grow"></span>
                <button class="btn btn-pri" type="button" (click)="finish()"><i class="fa-solid fa-check"></i> I've saved them</button>
              </div>
            }
          }
        </div>
      </section>
    </div>
  `,
  styles: `
    .wrap { max-width: 720px; margin: 8px auto; display: flex; flex-direction: column; gap: 16px; }
    .banner { display: flex; gap: 12px; align-items: flex-start; padding: 14px 18px; border-left: 4px solid var(--warn); }
    .banner > i { color: var(--warn); font-size: 20px; margin-top: 2px; }
    .sec { padding: 0; }
    .sec-head { display: flex; align-items: center; justify-content: space-between; gap: 10px; padding: 14px 18px; border-bottom: 1px solid var(--line-2); }
    .sec-head h3 { margin: 0; font-size: 15px; display: flex; align-items: center; gap: 8px; }
    .sec-head h3 i { color: var(--brand); }
    .sec-body { display: flex; flex-direction: column; gap: 16px; padding: 16px 18px 18px; }
    .m0 { margin: 0; }
    .how { padding-left: 18px; display: flex; flex-direction: column; gap: 4px; }
    .row { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; }
    .grow { flex: 1; min-width: 0; }
    .kv { display: grid; grid-template-columns: 150px minmax(0, 1fr); gap: 6px 14px; margin: 0; font-size: 14px; }
    .kv dt { color: var(--muted); }
    .kv dd { margin: 0; }
    .warn { color: var(--warn); }
    .danger-text { color: var(--danger); }
    .inline { display: grid; grid-template-columns: minmax(0, 1fr) auto; gap: 10px; align-items: end; padding-top: 14px; border-top: 1px solid var(--line-2); }
    .inline .btn { margin-bottom: 22px; }
    .scan { display: flex; gap: 20px; align-items: flex-start; }
    .scan img { flex: none; border: 1px solid var(--line); border-radius: 10px; image-rendering: pixelated; background: #fff; }
    .key { display: inline-block; padding: 6px 10px; border-radius: 8px; background: var(--bg); font-size: 14px; letter-spacing: 0.04em; word-break: break-all; }
    .enter { display: flex; flex-direction: column; gap: 12px; margin-top: 16px; }
    .ok { display: flex; gap: 8px; align-items: flex-start; padding: 12px 14px; border-radius: 10px; background: var(--ok-soft); font-size: 14px; }
    .ok i { color: var(--ok); margin-top: 2px; }
    .codes { display: grid; grid-template-columns: repeat(2, max-content); gap: 8px 28px; margin: 0; padding: 0; list-style: none; }
    .codes code { font-size: 15px; letter-spacing: 0.05em; }
    @media (max-width: 599px) {
      .scan { flex-direction: column; align-items: center; }
      .inline { grid-template-columns: minmax(0, 1fr); }
      .inline .btn { margin-bottom: 0; }
      .kv { grid-template-columns: minmax(0, 1fr); }
    }
  `,
})
export class SecurityPage implements OnInit {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly toast = inject(ToastService);
  private readonly base = `${environment.apiUrl}/api/auth/two-factor`;

  protected readonly status = signal<TwoFactorStatus | null>(null);
  protected readonly setup = signal<TwoFactorSetup | null>(null);
  protected readonly codes = signal<string[]>([]);
  protected readonly step = signal<Step>('status');
  protected readonly code = signal('');
  protected readonly password = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly field = signal<string | null>(null);
  /** Sent here by the guard: an admin who must turn it on first. */
  protected readonly forced = computed(() => !!this.auth.user()?.mustSetUpTwoFactor);

  /** Captured before the new session (which no longer says "must set up") replaces the old one. */
  private wasForced = false;
  private justEnabled = false;

  async ngOnInit(): Promise<void> {
    this.wasForced = this.forced();
    await this.load();
  }

  private async load(): Promise<void> {
    try {
      this.status.set(await firstValueFrom(this.http.get<TwoFactorStatus>(this.base)));
    } catch (e) {
      this.error.set(toProblem(e).message);
    }
  }

  protected async start(): Promise<void> {
    await this.run(async () => {
      const r = await firstValueFrom(this.http.post<{ setup: TwoFactorSetup; session: LoginResponse }>(`${this.base}/setup`, null));
      this.auth.apply(r.session);
      this.setup.set(r.setup);
      this.code.set('');
      this.step.set('scan');
      setTimeout(() => document.getElementById('code')?.focus());
    });
  }

  protected async enable(): Promise<void> {
    await this.run(async () => {
      const r = await firstValueFrom(this.http.post<{ codes: string[]; session: LoginResponse }>(`${this.base}/enable`, { code: this.code() }));
      this.auth.apply(r.session);
      this.codes.set(r.codes);
      this.setup.set(null);
      this.justEnabled = true;
      this.step.set('codes');
    });
  }

  protected async newCodes(): Promise<void> {
    await this.run(async () => {
      const r = await firstValueFrom(this.http.post<{ codes: string[] }>(`${this.base}/recovery-codes`, { code: this.code() }));
      this.codes.set(r.codes);
      this.step.set('codes');
    });
  }

  protected async turnOff(): Promise<void> {
    if (!confirm('Turn off two-factor sign-in? Signing in will need only your password.')) return;
    await this.run(async () => {
      this.auth.apply(await firstValueFrom(this.http.post<LoginResponse>(`${this.base}/disable`, { password: this.password() })));
      this.toast.ok('Two-factor sign-in turned off');
      await this.load();
    });
  }

  protected cancel(): void {
    this.setup.set(null);
    this.code.set('');
    this.error.set(null);
    this.step.set('status');
  }

  protected async finish(): Promise<void> {
    const justEnabled = this.justEnabled;
    this.justEnabled = false;
    this.codes.set([]);
    this.code.set('');
    this.step.set('status');
    await this.load();
    if (!justEnabled) return;
    this.toast.ok('Two-factor sign-in is on', 'Next time you sign in, have your phone ready.');
    // An admin sent here first: the new session carries their permissions, so carry on into the app.
    if (this.wasForced) await this.router.navigateByUrl(this.auth.user()?.bank ? '/portal' : '/');
  }

  protected async copy(): Promise<void> {
    try {
      await navigator.clipboard.writeText(this.codes().join('\n'));
      this.toast.ok('Copied');
    } catch {
      this.toast.error('Could not copy', 'Select the codes and copy them by hand.');
    }
  }

  protected download(): void {
    const text = `ValuPro recovery codes for ${this.auth.user()?.email ?? ''}\nEach code works once.\n\n${this.codes().join('\n')}\n`;
    const url = URL.createObjectURL(new Blob([text], { type: 'text/plain' }));
    const a = Object.assign(document.createElement('a'), { href: url, download: 'valupro-recovery-codes.txt' });
    a.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }

  private async run(action: () => Promise<void>): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    this.field.set(null);
    try {
      await action();
    } catch (e) {
      const p = toProblem(e);
      this.field.set(Object.keys(p.fields)[0] ?? null);
      this.error.set(Object.values(p.fields)[0] ?? p.message);
    } finally {
      this.password.set('');
      this.busy.set(false);
    }
  }
}
