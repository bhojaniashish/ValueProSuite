import { Component, inject, signal } from '@angular/core';
import { AbstractControl, NonNullableFormBuilder, ReactiveFormsModule, ValidationErrors, Validators } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { toProblem } from '../../core/api/problem';
import { AuthService } from '../../core/auth/auth.service';
import { BrandingService } from '../../core/branding/branding.service';

const matches = (group: AbstractControl): ValidationErrors | null =>
  group.get('newPassword')?.value === group.get('confirm')?.value ? null : { mismatch: true };

/** Choose a new password from an emailed reset link (/reset-password?email=…&token=…). */
@Component({
  selector: 'vp-reset-password',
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
          <h1>Choose a new password</h1>
          @if (done()) {
            <p class="sub">All set.</p>
            <div class="ok" role="status"><i class="fa-solid fa-circle-check"></i>
              <span>Your password is changed and you're signed out everywhere. Sign in with the new password.</span></div>
            <a class="primary as-btn" routerLink="/login">Sign in</a>
          } @else if (!email || !token) {
            <p class="sub">This link is incomplete.</p>
            <div class="alert" role="alert"><i class="fa-solid fa-circle-exclamation"></i> Open the link from the email again, or ask for a new one.</div>
            <div class="links"><a class="link" routerLink="/forgot-password">Ask for a new link</a></div>
          } @else {
            <p class="sub">For <b>{{ email }}</b>.</p>
            @if (error()) {
              <div class="alert" role="alert"><i class="fa-solid fa-circle-exclamation"></i> {{ error() }}</div>
              @if (linkExpired()) { <div class="links"><a class="link" routerLink="/forgot-password" [queryParams]="{ email }">Ask for a new link</a></div> }
            }
            <label for="new">New password</label>
            <input id="new" type="password" formControlName="newPassword" autocomplete="new-password" />
            @if (form.controls.newPassword.touched && form.controls.newPassword.invalid) {
              <span class="err">At least 10 characters, with upper and lower case letters and a number.</span>
            }
            <label for="confirm">Confirm new password</label>
            <input id="confirm" type="password" formControlName="confirm" autocomplete="new-password" />
            @if (form.controls.confirm.touched && form.hasError('mismatch')) { <span class="err">The two passwords are different.</span> }
            <button class="primary" type="submit" [disabled]="busy()">
              @if (busy()) { <i class="fa-solid fa-spinner fa-spin"></i> Saving… } @else { Save password }
            </button>
          }
        </form>
      </section>
    </div>
  `,
  styleUrl: './login.scss',
  styles: `.as-btn { display: grid; place-items: center; text-decoration: none; }`,
})
export class ResetPassword {
  private readonly auth = inject(AuthService);
  protected readonly brand = inject(BrandingService);
  private readonly query = inject(ActivatedRoute).snapshot.queryParamMap;
  protected readonly email = this.query.get('email') ?? '';
  private readonly token = this.query.get('token') ?? '';

  protected readonly busy = signal(false);
  protected readonly done = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly linkExpired = signal(false);

  protected readonly form = inject(NonNullableFormBuilder).group(
    {
      newPassword: ['', [Validators.required, Validators.minLength(10), Validators.pattern(/^(?=.*[a-z])(?=.*[A-Z])(?=.*\d).*$/)]],
      confirm: ['', Validators.required],
    },
    { validators: matches },
  );

  protected async submit(): Promise<void> {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    this.busy.set(true);
    this.error.set(null);
    this.linkExpired.set(false);
    try {
      await this.auth.resetPassword(this.email, this.token, this.form.controls.newPassword.value);
      this.done.set(true);
    } catch (e) {
      const p = toProblem(e);
      this.linkExpired.set('token' in p.fields);
      this.error.set(p.fields['token'] ?? p.fields['newPassword'] ?? p.message);
    } finally {
      this.busy.set(false);
    }
  }
}
