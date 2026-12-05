import { Component, computed, inject, signal } from '@angular/core';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { filter } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { BrandingService } from '../../core/branding/branding.service';
import { NotificationBell } from '../../layout/notification-bell';

/** The bank portal's frame: the firm's name, the user's bank, four tabs. No office sidebar. */
@Component({
  selector: 'vp-portal-shell',
  imports: [RouterOutlet, RouterLink, RouterLinkActive, NotificationBell],
  template: `
    <header class="top">
      <div class="bar">
        <a class="brand" routerLink="/portal">
          @if (brand.branding().logoUrl; as logo) { <span class="logo img"><img [src]="logo" alt="" /></span> }
          @else { <span class="logo"><i class="fa-solid fa-scale-balanced"></i></span> }
          <span class="word">{{ brand.branding().firmName }}<small>Bank portal</small></span>
        </a>
        @if (bank(); as b) {
          <span class="bankchip" [title]="b.bankName + (b.branchName ? ' · ' + b.branchName : ' · all branches')">
            <span class="code" [style.background]="b.brandColor">{{ b.shortCode }}</span>
            <span class="bn">{{ b.branchName ?? 'All branches' }}</span>
          </span>
        }
        <div class="spacer"></div>
        <vp-notification-bell allLink="/portal/notifications" />
        <div class="profile">
          <button class="profile-btn" type="button" (click)="menuOpen.update((v) => !v)" [attr.aria-expanded]="menuOpen()" aria-label="Account menu">
            <span class="avatar">{{ initials() }}</span>
            <span class="name">{{ auth.user()?.fullName }}</span>
            <i class="fa-solid fa-chevron-down caret"></i>
          </button>
          @if (menuOpen()) {
            <div class="menu" role="menu">
              <div class="menu-head">{{ auth.user()?.email }}</div>
              <a role="menuitem" routerLink="/portal/notifications"><i class="fa-regular fa-bell"></i> Notifications</a>
              <a role="menuitem" routerLink="/portal/security"><i class="fa-solid fa-shield-halved"></i> Two-factor sign-in</a>
              <a role="menuitem" routerLink="/portal/change-password"><i class="fa-solid fa-lock"></i> Change password</a>
              <button class="out" type="button" role="menuitem" (click)="auth.logout()"><i class="fa-solid fa-arrow-right-from-bracket"></i> Sign out</button>
            </div>
          }
        </div>
      </div>
      <nav class="tabs" aria-label="Bank portal">
        <a routerLink="/portal" routerLinkActive="on" [routerLinkActiveOptions]="{ exact: true }"><i class="fa-solid fa-gauge-high"></i> Overview</a>
        <a routerLink="/portal/cases" routerLinkActive="on"><i class="fa-solid fa-folder-open"></i> Cases</a>
        <a routerLink="/portal/requests" routerLinkActive="on"><i class="fa-solid fa-paper-plane"></i> Requests</a>
        <a routerLink="/portal/invoices" routerLinkActive="on"><i class="fa-solid fa-file-invoice"></i> Invoices</a>
      </nav>
    </header>
    <main class="content"><router-outlet /></main>
  `,
  styles: `
    :host { display: block; min-height: 100vh; background: var(--bg); }
    .top { position: sticky; top: 0; z-index: 30; background: var(--card); border-bottom: 1px solid var(--line); }
    .bar, .tabs { max-width: 1180px; margin: 0 auto; padding: 0 24px; }
    .bar { display: flex; align-items: center; gap: 14px; height: 62px; }
    .brand { display: flex; align-items: center; gap: 10px; color: var(--ink); text-decoration: none; min-width: 0; }
    .logo { display: grid; place-items: center; flex: none; width: 36px; height: 36px; border-radius: 10px; background: var(--brand); color: #fff; }
    .logo.img { background: none; }
    .logo img { max-width: 36px; max-height: 36px; object-fit: contain; }
    .word { display: flex; flex-direction: column; font-weight: 700; font-size: 15px; line-height: 1.15; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
    .word small { font-weight: 500; font-size: 11.5px; color: var(--muted); }
    .bankchip { display: inline-flex; align-items: center; gap: 8px; padding: 4px 10px 4px 4px; border: 1px solid var(--line); border-radius: 999px; min-width: 0; }
    .code { padding: 2px 8px; border-radius: 99px; color: #fff; font-size: 11px; font-weight: 700; }
    .bn { font-size: 12.5px; font-weight: 600; color: var(--ink-2); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; max-width: 220px; }
    .spacer { flex: 1; }
    .profile { position: relative; }
    .profile-btn { display: flex; align-items: center; gap: 8px; padding: 4px 8px; border-radius: 10px; }
    .profile-btn:hover { background: var(--bg-2); }
    .avatar { display: grid; place-items: center; width: 34px; height: 34px; border-radius: 50%; background: var(--brand-soft); color: var(--brand); font-weight: 700; font-size: 13px; }
    .name { font-weight: 600; font-size: 14px; }
    .caret { font-size: 11px; color: var(--muted); }
    .menu { position: absolute; right: 0; top: calc(100% + 6px); min-width: 220px; padding: 6px; background: var(--card); border: 1px solid var(--line);
      border-radius: var(--radius); box-shadow: var(--shadow-lg); }
    .menu-head { padding: 8px 10px; font-size: 12px; color: var(--muted); border-bottom: 1px solid var(--line-2); margin-bottom: 4px; }
    .menu a, .menu button { display: flex; align-items: center; gap: 10px; width: 100%; padding: 9px 10px; border-radius: 8px; color: var(--ink-2); font-size: 14px; text-decoration: none; }
    .menu a:hover, .menu button:hover { background: var(--bg-2); color: var(--brand); }
    .menu .out:hover { background: var(--danger-soft); color: var(--danger); }
    .tabs { display: flex; gap: 4px; overflow-x: auto; scrollbar-width: none; }
    .tabs a { display: inline-flex; align-items: center; gap: 8px; flex: none; padding: 12px 12px 11px; border-bottom: 2px solid transparent; margin-bottom: -1px;
      font-size: 13.5px; font-weight: 600; color: var(--muted); text-decoration: none; }
    .tabs a:hover { color: var(--ink-2); }
    .tabs a.on { color: var(--brand); border-bottom-color: var(--brand); }
    .content { max-width: 1180px; margin: 0 auto; padding: 24px; }
    @media (max-width: 767px) {
      .bar, .tabs { padding: 0 16px; }
      .content { padding: 16px; }
      .name, .caret, .word small { display: none; }
      .bn { max-width: 110px; }
    }
    @media (max-width: 479px) { .word { display: none; } }
  `,
})
export class PortalShell {
  protected readonly auth = inject(AuthService);
  protected readonly brand = inject(BrandingService);
  protected readonly menuOpen = signal(false);
  protected readonly bank = computed(() => this.auth.user()?.bank ?? null);
  protected readonly initials = computed(() =>
    (this.auth.user()?.fullName ?? '?').split(' ').map((p) => p[0]).slice(0, 2).join('').toUpperCase(),
  );

  constructor() {
    void this.auth.refreshProfile();
    inject(Router).events.pipe(filter((e) => e instanceof NavigationEnd)).subscribe(() => this.menuOpen.set(false));
  }
}
