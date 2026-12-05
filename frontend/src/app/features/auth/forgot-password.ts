import { HttpErrorResponse } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';
import { BrandingService } from '../../core/branding/branding.service';

/** Asks for a password reset link by email. Answers the same whether or not the address has an account. */
@Component({
  selector: 'vp-forgot-password',
  imports: [ReactiveFormsModule, RouterLink],
  template: `
    <div class="wrap">
      <section class="hero" aria-hidden="true">
        <div class="brand">
          @if (brand.branding().logoUrl; as logo) { <span class="logo img"><img [src]="logo" alt="" /></span> }
          @else { <span class="logo"><i class="fa-solid fa-scale-balanced"></i></span> }
          {{ brand.branding().firmName }}
        </div>
        <h2>Property valuation, from site visit to signed report.</h2>
        <p>Assignments, inspections, valuation, reports and billing for valuation firms.</p>
      </section>

      <section class="panel">
        <form class="large" [formGroup]="form" (ngSubmit)="submit()" novalidate>
          <h1>Forgot password</h1>
          @if (sent()) {
            <p class="sub">Check your email.</p>
            <div class="ok" role="status"><i class="fa-solid fa-envelope-circle-check"></i>
              <span>If <b>{{ form.controls.email.value }}</b> belongs to an active account, a link to choose a new password is on its way.
                It works once, for 2 hours. Check the spam folder too.</span>
            </div>
            <div class="links"><a class="link" routerLink="/login"><i class="fa-solid fa-arrow-left"></i> Back to sign in</a></div>
          } @else {
            <p class="sub">Enter your account's email and we'll send you a link to choose a new password.</p>
            @if (error()) { <div class="alert" role="alert"><i class="fa-solid fa-circle-exclamation"></i> {{ error() }}</div> }
            <label for="email">Email</label>
            <input id="email" type="email" formControlName="email" autocomplete="username" inputmode="email" />
            @if (form.controls.email.touched && form.controls.email.invalid) { <span class="err">Enter a valid email address.</span> }
            <button class="primary" type="submit" [disabled]="busy()">
              @if (busy()) { <i class="fa-solid fa-spinner fa-spin"></i> Sending… } @else { Email me a link }
            </button>
            <div class="links">
              <a class="link" routerLink="/login"><i class="fa-solid fa-arrow-left"></i> Back to sign in</a>
            </div>
            <p class="small muted">No email arriving? Your firm's admin can also give you a temporary password from Users.</p>
          }
        </form>
      </section>
    </div>
  `,
  styleUrl: './login.scss',
})
export class ForgotPassword {
  private readonly auth = inject(AuthService);
  protected readonly brand = inject(BrandingService);
  protected readonly busy = signal(false);
  protected readonly sent = signal(false);
  protected readonly error = signal<string | null>(null);

  protected readonly form = inject(NonNullableFormBuilder).group({
    email: [inject(ActivatedRoute).snapshot.queryParamMap.get('email') ?? '', [Validators.required, Validators.email]],
  });

  protected async submit(): Promise<void> {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    this.busy.set(true);
    this.error.set(null);
    try {
      await this.auth.forgotPassword(this.form.controls.email.value.trim());
      this.sent.set(true);
    } catch (e) {
      this.error.set(e instanceof HttpErrorResponse && e.status === 429
        ? 'Too many requests. Please wait a few minutes and try again.'
        : 'Could not reach the server. Please try again.');
    } finally {
      this.busy.set(false);
    }
  }
}
