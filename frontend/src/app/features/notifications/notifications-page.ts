import { Component, computed, inject, OnInit, signal } from '@angular/core';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { toProblem } from '../../core/api/problem';
import { Permission } from '../../core/auth/auth.models';
import { AuthService } from '../../core/auth/auth.service';
import { kindMeta, NotificationItem, NotificationPrefs, NotificationsService } from '../../core/notifications/notifications.service';
import { timeAgo } from '../../core/ui/format';
import { ToastService } from '../../core/ui/toast';

/** All my alerts, and what I want by email. */
@Component({
  selector: 'vp-notifications-page',
  template: `
    <div class="page-head">
      <div>
        <h2>Notifications</h2>
        <p>Alerts about your cases, reviews and follow-ups, and which of them you also get by email.</p>
      </div>
    </div>

    <div class="layout">
      <section class="card list">
        <div class="head">
          <div class="seg" role="group" aria-label="Show">
            <button type="button" [class.on]="!unreadOnly()" (click)="setUnread(false)">All</button>
            <button type="button" [class.on]="unreadOnly()" (click)="setUnread(true)">Unread @if (svc.unread()) { ({{ svc.unread() }}) }</button>
          </div>
          @if (svc.unread()) { <button class="btn btn-ghost btn-sm" type="button" (click)="readAll()"><i class="fa-solid fa-check-double"></i> Mark all read</button> }
        </div>
        @if (error(); as e) {
          <p class="none">{{ e }}</p>
        } @else if (items().length) {
          <ul>
            @for (n of items(); track n.id) {
              <li>
                <button type="button" class="row" [class.unread]="!n.read" (click)="go(n)">
                  <span class="ic" [class]="meta(n.kind).badge"><i class="fa-solid" [class]="meta(n.kind).icon"></i></span>
                  <span class="txt">
                    <b>{{ n.title }}</b>
                    @if (n.body) { <span class="body">{{ n.body }}</span> }
                    <span class="when" [title]="full(n.createdAt)">{{ ago(n.createdAt) }}</span>
                  </span>
                  @if (!n.read) { <i class="dot" aria-label="Unread"></i> }
                </button>
              </li>
            }
          </ul>
          @if (more()) { <button class="btn btn-ghost more" type="button" (click)="loadMore()">Show older</button> }
        } @else if (!loading()) {
          <div class="calm"><i class="fa-regular fa-bell"></i><span>{{ unreadOnly() ? 'Nothing unread.' : 'No notifications yet.' }}</span></div>
        }
      </section>

      <aside class="side">
        <section class="card prefs">
          <h3>Email me</h3>
          @if (prefs(); as p) {
            @if (!p.emailReady) {
              <p class="alert-inline">Email isn't set up for the firm yet (Settings → Email), so these go nowhere for now.</p>
            } @else if (!p.email) {
              <p class="alert-inline">Your account has no email address.</p>
            }
            <label class="opt">
              <span class="switch"><input type="checkbox" [checked]="p.emailInstant" (change)="save({ emailInstant: $any($event.target).checked })" /><span class="track"></span></span>
              <span><b>As things happen</b><span class="small muted">A case assigned to you, sent back, ready for your review, approved or cancelled; a follow-up added for you.</span></span>
            </label>
            <label class="opt">
              <span class="switch"><input type="checkbox" [checked]="p.emailDigest" (change)="save({ emailDigest: $any($event.target).checked })" /><span class="track"></span></span>
              <span><b>Morning summary</b><span class="small muted">Around 7 am: today's site visits, cases due soon or late, reviews waiting, and today's follow-ups. Only sent when there's something on.</span></span>
            </label>
            @if (p.email) { <p class="small muted to">Sent to {{ p.email }}</p> }
          } @else {
            <p class="small muted">Loading…</p>
          }
        </section>

        @if (canRun()) {
          <section class="card prefs">
            <h3>Morning run</h3>
            <p class="small muted">Raises today's visit, overdue and follow-up alerts and sends the summaries. It runs by itself each morning; run it now to try it.</p>
            <button class="btn btn-ghost" type="button" [disabled]="running()" (click)="runNow()">
              <i class="fa-solid" [class]="running() ? 'fa-spinner fa-spin' : 'fa-paper-plane'"></i> Run now
            </button>
          </section>
        }
      </aside>
    </div>
  `,
  styles: `
    :host { display: flex; flex-direction: column; gap: 16px; }
    .layout { display: grid; grid-template-columns: minmax(0, 1fr) 340px; gap: 16px; align-items: start; }
    @media (max-width: 991px) { .layout { grid-template-columns: minmax(0, 1fr); } }
    .list { padding: 0; overflow: hidden; }
    .head { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 10px; padding: 12px 16px; border-bottom: 1px solid var(--line-2); }
    .seg { display: inline-flex; padding: 3px; border: 1px solid var(--line); border-radius: 10px; }
    .seg button { padding: 6px 12px; border-radius: 7px; font-size: 13px; font-weight: 600; color: var(--muted); }
    .seg button.on { background: var(--brand-soft); color: var(--brand); }
    ul { margin: 0; padding: 0; list-style: none; }
    li + li { border-top: 1px solid var(--line-2); }
    .row { display: flex; align-items: flex-start; gap: 12px; width: 100%; padding: 13px 16px; text-align: left; }
    .row:hover { background: var(--bg); }
    .row.unread { background: color-mix(in srgb, var(--brand) 4%, white); }
    .ic { display: grid; place-items: center; flex: none; width: 34px; height: 34px; border-radius: 10px; font-size: 14px; }
    .txt { display: flex; flex: 1; flex-direction: column; gap: 3px; min-width: 0; }
    .txt b { font-size: 14px; font-weight: 600; }
    .body { font-size: 13px; color: var(--ink-2); }
    .when { font-size: 12px; color: var(--muted); }
    .dot { flex: none; width: 9px; height: 9px; margin-top: 7px; border-radius: 50%; background: var(--brand); }
    .more { display: flex; margin: 10px auto 14px; }
    .none { margin: 0; padding: 24px 16px; color: var(--muted); }
    .calm { display: flex; flex-direction: column; align-items: center; gap: 8px; padding: 48px 16px; color: var(--muted); i { font-size: 24px; color: var(--muted-2); } }
    .side { display: flex; flex-direction: column; gap: 16px; }
    .prefs { display: flex; flex-direction: column; gap: 14px; padding: 16px 18px; }
    .prefs h3 { margin: 0; font-size: 15px; }
    .prefs p { margin: 0; }
    .opt { display: flex; align-items: flex-start; gap: 12px; cursor: pointer; }
    .opt > span:last-child { display: flex; flex-direction: column; gap: 2px; }
    .opt b { font-size: 13.5px; }
    .prefs .btn { align-self: flex-start; }
  `,
})
export class NotificationsPage implements OnInit {
  protected readonly svc = inject(NotificationsService);
  private readonly router = inject(Router);
  private readonly toast = inject(ToastService);
  private readonly auth = inject(AuthService);

  protected readonly meta = kindMeta;
  protected readonly ago = timeAgo;
  protected readonly canRun = computed(() => this.auth.hasPermission(Permission.settingsManage));

  protected readonly items = signal<NotificationItem[]>([]);
  protected readonly unreadOnly = signal(false);
  protected readonly loading = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly take = signal(30);
  protected readonly more = signal(false);
  protected readonly prefs = signal<NotificationPrefs | null>(null);
  protected readonly running = signal(false);

  async ngOnInit(): Promise<void> {
    void this.load();
    try {
      this.prefs.set(await firstValueFrom(this.svc.prefs()));
    } catch {
      /* the card stays on "Loading…" */
    }
  }

  private async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      const r = await firstValueFrom(this.svc.list(this.unreadOnly(), this.take()));
      this.items.set(r.items);
      this.svc.unread.set(r.unread);
      this.more.set(r.items.length === this.take() && this.take() < 100);
    } catch (e) {
      this.error.set(toProblem(e).message);
    } finally {
      this.loading.set(false);
    }
  }

  protected setUnread(v: boolean): void {
    this.unreadOnly.set(v);
    this.take.set(30);
    void this.load();
  }

  protected loadMore(): void {
    this.take.update((t) => Math.min(100, t + 30));
    void this.load();
  }

  protected async go(n: NotificationItem): Promise<void> {
    if (!n.read) {
      this.items.update((list) => list.map((x) => (x.id === n.id ? { ...x, read: true } : x)));
      void this.svc.markRead(n.id);
    }
    if (n.link) await this.router.navigateByUrl(n.link);
  }

  protected async readAll(): Promise<void> {
    await this.svc.markAllRead();
    this.items.update((list) => list.map((x) => ({ ...x, read: true })));
    if (this.unreadOnly()) void this.load();
  }

  protected async save(change: Partial<{ emailInstant: boolean; emailDigest: boolean }>): Promise<void> {
    const p = this.prefs();
    if (!p) return;
    try {
      this.prefs.set(await firstValueFrom(this.svc.savePrefs({ emailInstant: p.emailInstant, emailDigest: p.emailDigest, ...change })));
      this.toast.ok('Saved');
    } catch (e) {
      this.toast.error('Could not save', toProblem(e).message);
    }
  }

  protected async runNow(): Promise<void> {
    this.running.set(true);
    try {
      const r = await firstValueFrom(this.svc.runDaily());
      this.toast.ok('Morning run done', `${r.created} new alert${r.created === 1 ? '' : 's'}, ${r.digests} summar${r.digests === 1 ? 'y' : 'ies'} emailed`);
      void this.svc.refresh();
      void this.load();
    } catch (e) {
      this.toast.error('Could not run', toProblem(e).message);
    } finally {
      this.running.set(false);
    }
  }

  protected full(iso: string): string {
    return new Date(iso).toLocaleString('en-IN', { dateStyle: 'medium', timeStyle: 'short' });
  }
}
