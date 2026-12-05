import { HttpClient, HttpParams } from '@angular/common/http';
import { DestroyRef, inject, Injectable, signal } from '@angular/core';
import { firstValueFrom, Observable } from 'rxjs';
import { environment } from '../../../environments/environment';

export interface NotificationItem {
  id: string; kind: string; title: string; body: string | null; link: string | null; createdAt: string; read: boolean;
}
export interface NotificationList { unread: number; items: NotificationItem[] }
export interface NotificationPrefs { emailInstant: boolean; emailDigest: boolean; emailReady: boolean; email: string | null }
export interface DailyRunResult { date: string; alreadyRan: boolean; created: number; digests: number }

/** Icon and colour per kind of alert. */
export const KIND_META: Record<string, { icon: string; badge: string }> = {
  assigned: { icon: 'fa-user-plus', badge: 'b-brand' },
  reviewer: { icon: 'fa-user-check', badge: 'b-purple' },
  returned: { icon: 'fa-rotate-left', badge: 'b-danger' },
  review: { icon: 'fa-magnifying-glass-chart', badge: 'b-warn' },
  approved: { icon: 'fa-circle-check', badge: 'b-ok' },
  cancelled: { icon: 'fa-ban', badge: 'b-gray' },
  reopened: { icon: 'fa-folder-open', badge: 'b-info' },
  'visit-booked': { icon: 'fa-location-dot', badge: 'b-info' },
  entry: { icon: 'fa-thumbtack', badge: 'b-warn' },
  'visits-today': { icon: 'fa-calendar-day', badge: 'b-info' },
  overdue: { icon: 'fa-triangle-exclamation', badge: 'b-danger' },
  'invoice-overdue': { icon: 'fa-indian-rupee-sign', badge: 'b-gold' },
  'entry-today': { icon: 'fa-bell', badge: 'b-teal' },
  request: { icon: 'fa-inbox', badge: 'b-brand' },
  'request-accepted': { icon: 'fa-circle-check', badge: 'b-ok' },
  'request-declined': { icon: 'fa-circle-xmark', badge: 'b-danger' },
  'report-ready': { icon: 'fa-file-signature', badge: 'b-ok' },
  'dsc-expiring': { icon: 'fa-certificate', badge: 'b-warn' },
};
export const kindMeta = (k: string) => KIND_META[k] ?? { icon: 'fa-bell', badge: 'b-gray' };

/** The bell's unread count (polled every minute while the page is visible) and the calls behind it. */
@Injectable({ providedIn: 'root' })
export class NotificationsService {
  private readonly http = inject(HttpClient);
  private readonly base = `${environment.apiUrl}/api/notifications`;

  readonly unread = signal(0);
  private timer?: ReturnType<typeof setInterval>;

  /** Starts polling; stops when the caller (the shell) is destroyed. */
  watch(destroyRef: DestroyRef): void {
    void this.refresh();
    clearInterval(this.timer);
    this.timer = setInterval(() => {
      if (document.visibilityState === 'visible') void this.refresh();
    }, 60_000);
    const onVisible = () => document.visibilityState === 'visible' && void this.refresh();
    document.addEventListener('visibilitychange', onVisible);
    destroyRef.onDestroy(() => {
      clearInterval(this.timer);
      document.removeEventListener('visibilitychange', onVisible);
    });
  }

  async refresh(): Promise<void> {
    try {
      this.unread.set(await firstValueFrom(this.http.get<number>(`${this.base}/unread`)));
    } catch {
      /* keep the last count */
    }
  }

  list(unreadOnly = false, take = 30): Observable<NotificationList> {
    return this.http.get<NotificationList>(this.base, { params: new HttpParams().set('unreadOnly', unreadOnly).set('take', take) });
  }

  async markRead(id: string): Promise<void> {
    await firstValueFrom(this.http.post<void>(`${this.base}/${id}/read`, {}));
    void this.refresh();
  }

  async markAllRead(): Promise<void> {
    await firstValueFrom(this.http.post<void>(`${this.base}/read-all`, {}));
    this.unread.set(0);
  }

  prefs(): Observable<NotificationPrefs> {
    return this.http.get<NotificationPrefs>(`${this.base}/settings`);
  }
  savePrefs(p: { emailInstant: boolean; emailDigest: boolean }): Observable<NotificationPrefs> {
    return this.http.put<NotificationPrefs>(`${this.base}/settings`, p);
  }
  runDaily(): Observable<DailyRunResult> {
    return this.http.post<DailyRunResult>(`${this.base}/run-daily`, {});
  }
}
