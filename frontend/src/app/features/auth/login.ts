import { HttpErrorResponse } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';
import { BrandingService } from '../../core/branding/branding.service';

@Component({
  selector: 'vp-login',
  imports: [ReactiveFormsModule, RouterLink],
  templateUrl: './login.html',
  styleUrl: './login.scss',
})
export class Login {
  private readonly auth = inject(AuthService);
  protected readonly brand = inject(BrandingService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly showPassword = signal(false);
  /** Set after the password step when the account uses two-factor sign-in. */
  protected readonly challenge = signal<string | null>(null);
  protected readonly useRecovery = signal(false);

  protected readonly form = inject(NonNullableFormBuilder).group({
    email: ['', [Validators.required, Validators.email]],
    password: ['', Validators.required],
  });
  protected readonly code = inject(NonNullableFormBuilder).control('', Validators.required);

  protected async submit(): Promise<void> {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    await this.run(async () => {
      const challenge = await this.auth.login(this.form.getRawValue());
      if (challenge) {
        this.challenge.set(challenge);
        this.code.reset();
        setTimeout(() => document.getElementById('code')?.focus());
      } else {
        await this.done();
      }
    }, 'Invalid email or password.');
  }

  protected async submitCode(): Promise<void> {
    if (this.code.invalid) {
      this.code.markAsTouched();
      return;
    }
    await this.run(async () => {
      await this.auth.loginTwoFactor(this.challenge()!, this.code.value);
      await this.done();
    }, "That code didn't work. Codes change every 30 seconds: try the newest one. If this keeps happening, start again.");
  }

  /** Back to the password step (the challenge lasts 5 minutes). */
  protected restart(): void {
    this.challenge.set(null);
    this.useRecovery.set(false);
    this.error.set(null);
    this.form.controls.password.reset();
  }

  private async done(): Promise<void> {
    const returnUrl = this.route.snapshot.queryParamMap.get('returnUrl');
    await this.router.navigateByUrl(returnUrl?.startsWith('/') && !returnUrl.startsWith('//') ? returnUrl : '/');
  }

  private async run(action: () => Promise<void>, unauthorized: string): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      await action();
    } catch (e) {
      this.error.set(
        e instanceof HttpErrorResponse && e.status === 401
          ? unauthorized
          : e instanceof HttpErrorResponse && e.status === 429
            ? 'Too many attempts. Please wait a minute and try again.'
            : 'Could not reach the server. Please try again.',
      );
    } finally {
      this.busy.set(false);
    }
  }
}
