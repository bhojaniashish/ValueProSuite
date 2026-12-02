import { Component, computed, inject, OnInit, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { toProblem } from '../../core/api/problem';
import { AuthService } from '../../core/auth/auth.service';
import { day, money, STATE_META } from '../billing/billing.api';
import { saveBlob } from '../photos/photos.api';
import { openBlob, PortalApi, PortalInvoice, PortalInvoiceList } from './portal.api';

@Component({
  selector: 'vp-portal-invoices',
  template: `
    <div class="page-head">
      <div><h2>Invoices</h2><p>Valuation fee invoices raised to your {{ scope() }}, with what is still unpaid.</p></div>
    </div>

    @if (data(); as d) {
      <div class="stats two">
        <div class="card stat">
          <span class="ic b-warn"><i class="fa-solid fa-hourglass-half"></i></span>
          <div><b class="tnum">{{ money(d.outstanding) }}</b><span>Unpaid</span></div>
        </div>
        <div class="card stat">
          <span class="ic" [class]="d.overdueCount ? 'b-danger' : 'b-ok'"><i class="fa-solid" [class]="d.overdueCount ? 'fa-triangle-exclamation' : 'fa-circle-check'"></i></span>
          <div><b class="tnum">{{ d.overdueCount }}</b><span>Past due date</span></div>
        </div>
      </div>
    }

    <div class="card list-card">
      <div class="toolbar">
        <div class="chips" role="group" aria-label="Show">
          <button type="button" class="chip" [class.on]="unpaidOnly()" (click)="unpaidOnly.set(true)">Unpaid</button>
          <button type="button" class="chip" [class.on]="!unpaidOnly()" (click)="unpaidOnly.set(false)">All</button>
        </div>
        @if (!data() && !error()) { <i class="fa-solid fa-spinner fa-spin muted"></i> }
      </div>
      @if (error()) {
        <div class="empty"><i class="fa-solid fa-triangle-exclamation"></i><b>Could not load invoices</b><span>{{ error() }}</span>
          <button class="btn btn-soft btn-sm" type="button" (click)="load()">Try again</button></div>
      } @else if (data() && !shown().length) {
        <div class="empty"><i class="fa-solid fa-file-invoice"></i><b>{{ unpaidOnly() ? 'Nothing unpaid' : 'No invoices yet' }}</b>
          <span>{{ unpaidOnly() ? 'All invoices are settled.' : 'Invoices appear here once they are issued.' }}</span></div>
      } @else {
        <div class="list">
          @for (i of shown(); track i.id) {
            <div class="row">
              <div class="main">
                <div class="l1"><span class="num">{{ i.number }}</span><span class="badge" [class]="state[i.state].badge">{{ state[i.state].label }}</span></div>
                <span class="small muted">{{ day(i.invoiceDate) }}@if (i.cases.length) { · {{ i.cases.join(', ') }} }</span>
                @if (i.received || i.tds) {
                  <span class="small muted">Received {{ money(i.received) }}@if (i.tds) { · TDS {{ money(i.tds) }} }</span>
                }
              </div>
              <div class="val">
                <b class="tnum">{{ money(i.total) }}</b>
                <span class="small" [class.muted]="!i.outstanding" [class.warn]="i.state === 'Overdue'">
                  @if (i.outstanding) { {{ money(i.outstanding) }} due {{ day(i.dueDate) }} } @else { Settled }
                </span>
                <span class="acts">
                  <button class="btn btn-soft btn-sm" type="button" [disabled]="busy() === i.id" (click)="view(i)"><i class="fa-solid fa-eye"></i> PDF</button>
                  <button class="btn btn-ghost btn-sm" type="button" [disabled]="busy() === i.id" (click)="download(i)" aria-label="Download invoice"><i class="fa-solid fa-download"></i></button>
                </span>
              </div>
            </div>
          }
        </div>
      }
    </div>
  `,
  styleUrl: './portal-page.scss',
  styles: `
    .stats.two { grid-template-columns: repeat(2, minmax(0, 260px)); }
    @media (max-width: 599px) { .stats.two { grid-template-columns: repeat(2, minmax(0, 1fr)); } }
    .acts { display: flex; gap: 6px; }
  `,
})
export class PortalInvoices implements OnInit {
  private readonly api = inject(PortalApi);
  private readonly auth = inject(AuthService);
  protected readonly data = signal<PortalInvoiceList | null>(null);
  protected readonly error = signal<string | null>(null);
  protected readonly busy = signal<string | null>(null);
  protected readonly unpaidOnly = signal(true);
  protected readonly state = STATE_META;
  protected readonly money = money;
  protected readonly day = day;
  protected readonly scope = computed(() => (this.auth.user()?.bank?.branchId ? 'branch' : 'bank'));
  protected readonly shown = computed(() => (this.data()?.items ?? []).filter((i) => !this.unpaidOnly() || i.outstanding > 0));

  ngOnInit(): void {
    void this.load();
  }

  protected async load(): Promise<void> {
    this.error.set(null);
    try {
      const d = await firstValueFrom(this.api.invoices());
      this.data.set(d);
      if (!d.outstanding && d.items.length) this.unpaidOnly.set(false);
    } catch (e) {
      this.error.set(toProblem(e).message);
    }
  }

  private fileName(i: PortalInvoice): string {
    return `Invoice-${i.number.replace(/[^\w-]+/g, '-')}.pdf`;
  }

  protected async view(i: PortalInvoice): Promise<void> {
    await this.fetch(i, (b) => openBlob(b, this.fileName(i)));
  }

  protected async download(i: PortalInvoice): Promise<void> {
    await this.fetch(i, (b) => saveBlob(b, this.fileName(i)), true);
  }

  private async fetch(i: PortalInvoice, use: (b: Blob) => void, download = false): Promise<void> {
    this.busy.set(i.id);
    try {
      use(await firstValueFrom(this.api.invoicePdf(i.id, download)));
    } catch (e) {
      alert(toProblem(e).message);
    } finally {
      this.busy.set(null);
    }
  }
}
