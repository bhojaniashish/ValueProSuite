import { Component, DestroyRef, ElementRef, inject, input, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { kindMeta, NotificationItem, NotificationsService } from '../core/notifications/notifications.service';
import { timeAgo } from '../core/ui/format';

/** Bell in the top bar: unread badge, and a panel with the latest alerts. */
@Component({
  selector: 'vp-notification-bell',
  imports: [RouterLink],
  host: { '(document:click)': 'outside($event)', '(document:keydown.escape)': 'open.set(false)' },
  template: `
    <button class="icon-btn bell" type="button" (click)="toggle()" [attr.aria-expanded]="open()"
      [attr.aria-label]="svc.unread() ? svc.unread() + ' unread notifications' : 'Notifications'">
      <i class="fa-regular fa-bell"></i>
      @if (svc.unread()) { <span class="count">{{ svc.unread() > 99 ? '99+' : svc.unread() }}</span> }
    </button>
    @if (open()) {
      <div class="panel" role="dialog" aria-label="Notifications">
        <div class="ph">
          <b>Notifications</b>
          @if (svc.unread()) { <button type="button" class="lnk" (click)="readAll()">Mark all read</button> }
        </div>
        @if (loading() && !items().length) {
          <p class="none"><i class="fa-solid fa-spinner fa-spin"></i></p>
        } @else if (items().length) {
          <ul>
            @for (n of items(); track n.id) {
              <li>
                <button type="button" class="row" [class.unread]="!n.read" (click)="go(n)">
                  <span class="ic" [class]="meta(n.kind).badge"><i class="fa-solid" [class]="meta(n.kind).icon"></i></span>
                  <span class="txt">
                    <b>{{ n.title }}</b>
                    @if (n.body) { <span class="body">{{ n.body }}</span> }
                    <span class="when">{{ ago(n.createdAt) }}</span>
                  </span>
                  @if (!n.read) { <i class="dot" aria-label="Unread"></i> }
                </button>
              </li>
            }
          </ul>
        } @else {
          <p class="none">You're all caught up.</p>
        }
        <a class="pf" [routerLink]="allLink()" (click)="open.set(false)">See all and email settings <i class="fa-solid fa-arrow-right"></i></a>
      </div>
    }
  `,
  styles: `
    :host { position: relative; }
    .icon-btn { position: relative; display: grid; place-items: center; width: 40px; height: 40px; border-radius: 10px; color: var(--ink-2); font-size: 17px; }
    .icon-btn:hover { background: var(--bg-2); }
    .count { position: absolute; top: 4px; right: 3px; min-width: 17px; height: 17px; padding: 0 4px; border-radius: 9px; background: var(--danger);
      color: #fff; font-size: 10.5px; font-weight: 700; line-height: 17px; text-align: center; box-shadow: 0 0 0 2px var(--card); }
    .panel { position: absolute; right: -60px; top: calc(100% + 6px); z-index: 120; display: flex; flex-direction: column; width: 380px; max-height: min(560px, 80vh);
      background: var(--card); border: 1px solid var(--line); border-radius: var(--radius); box-shadow: var(--shadow-lg); overflow: hidden; }
    .ph { display: flex; align-items: center; justify-content: space-between; padding: 12px 14px; border-bottom: 1px solid var(--line-2); }
    .lnk { color: var(--brand); font-size: 12.5px; font-weight: 600; }
    ul { flex: 1; margin: 0; padding: 0; list-style: none; overflow-y: auto; }
    li + li { border-top: 1px solid var(--line-2); }
    .row { display: flex; align-items: flex-start; gap: 10px; width: 100%; padding: 11px 14px; text-align: left; }
    .row:hover { background: var(--bg); }
    .row.unread { background: color-mix(in srgb, var(--brand) 4%, white); }
    .ic { display: grid; place-items: center; flex: none; width: 30px; height: 30px; border-radius: 9px; font-size: 12.5px; }
    .txt { display: flex; flex: 1; flex-direction: column; gap: 2px; min-width: 0; }
    .txt b { font-size: 13px; font-weight: 600; color: var(--ink); }
    .body { font-size: 12.5px; color: var(--ink-2); display: -webkit-box; -webkit-line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden; }
    .when { font-size: 11.5px; color: var(--muted); }
    .dot { flex: none; width: 8px; height: 8px; margin-top: 6px; border-radius: 50%; background: var(--brand); }
    .none { margin: 0; padding: 28px 14px; text-align: center; color: var(--muted); font-size: 13px; }
    .pf { display: flex; align-items: center; justify-content: center; gap: 6px; padding: 11px; border-top: 1px solid var(--line-2);
      color: var(--brand); font-size: 13px; font-weight: 600; text-decoration: none; }
    .pf:hover { background: var(--bg); }
    @media (max-width: 599px) { .panel { position: fixed; left: 8px; right: 8px; top: 60px; width: auto; } }
  `,
})
export class NotificationBell {
  protected readonly svc = inject(NotificationsService);
  private readonly router = inject(Router);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  /** Where "See all" goes (the bank portal has its own page). */
  readonly allLink = input('/notifications');
  protected readonly open = signal(false);
  protected readonly items = signal<NotificationItem[]>([]);
  protected readonly loading = signal(false);
  protected readonly meta = kindMeta;
  protected readonly ago = timeAgo;

  constructor() {
    this.svc.watch(inject(DestroyRef));
  }

  protected toggle(): void {
    this.open.update((v) => !v);
    if (this.open()) void this.load();
  }

  protected outside(e: MouseEvent): void {
    if (this.open() && !this.host.nativeElement.contains(e.target as Node)) this.open.set(false);
  }

  private async load(): Promise<void> {
    this.loading.set(true);
    try {
      const r = await firstValueFrom(this.svc.list(false, 15));
      this.items.set(r.items);
      this.svc.unread.set(r.unread);
    } catch {
      /* keep what we had */
    } finally {
      this.loading.set(false);
    }
  }

  protected async go(n: NotificationItem): Promise<void> {
    this.open.set(false);
    if (!n.read) {
      this.items.update((list) => list.map((x) => (x.id === n.id ? { ...x, read: true } : x)));
      void this.svc.markRead(n.id);
    }
    if (n.link) await this.router.navigateByUrl(n.link);
  }

  protected async readAll(): Promise<void> {
    await this.svc.markAllRead();
    this.items.update((list) => list.map((x) => ({ ...x, read: true })));
  }
}
