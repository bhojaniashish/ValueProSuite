import { Component, inject, OnInit, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { toProblem } from '../../core/api/problem';
import { shortDate } from '../assignments/assignments.api';
import { money } from '../billing/billing.api';
import { PortalApi, portalStatus, PortalSummary } from './portal.api';
import { PortalRequestDialog } from './request-dialog';

@Component({
  selector: 'vp-portal-overview',
  imports: [RouterLink, PortalRequestDialog],
  template: `
    <div class="page-head">
      <div>
        <h2>{{ s()?.me?.bankName ?? 'Bank portal' }}</h2>
        <p>
          @if (s(); as x) { {{ x.me.branchName ?? 'All branches' }} · cases valued by {{ x.me.firmName }} }
          @else { Your valuation cases, signed reports and invoices. }
        </p>
      </div>
      <button class="btn btn-pri" type="button" [disabled]="!s()" (click)="raising.set(true)"><i class="fa-solid fa-paper-plane"></i> Request a valuation</button>
    </div>

    @if (error()) {
      <div class="card empty"><i class="fa-solid fa-triangle-exclamation"></i><b>Could not load the portal</b><span>{{ error() }}</span>
        <button class="btn btn-soft btn-sm" type="button" (click)="load()">Try again</button></div>
    } @else if (s(); as x) {
      <div class="stats">
        <a class="card stat link-stat" routerLink="/portal/cases">
          <span class="ic b-brand"><i class="fa-solid fa-folder-open"></i></span>
          <div><b class="tnum">{{ x.open }}</b><span>Open cases · {{ x.dueThisWeek }} due this week</span></div>
        </a>
        <a class="card stat link-stat" routerLink="/portal/cases">
          <span class="ic" [class]="x.overdue ? 'b-danger' : 'b-gray'"><i class="fa-solid fa-clock"></i></span>
          <div><b class="tnum">{{ x.overdue }}</b><span>Past due date</span></div>
        </a>
        <a class="card stat link-stat" routerLink="/portal/cases" [queryParams]="{ show: 'Done' }">
          <span class="ic b-ok"><i class="fa-solid fa-file-signature"></i></span>
          <div><b class="tnum">{{ x.submittedLast30Days }}</b><span>Reports sent · last 30 days</span></div>
        </a>
        <a class="card stat link-stat" routerLink="/portal/invoices">
          <span class="ic" [class]="x.overdueInvoices ? 'b-danger' : 'b-warn'"><i class="fa-solid fa-indian-rupee-sign"></i></span>
          <div><b class="tnum">{{ money(x.outstanding) }}</b><span>Unpaid fees@if (x.overdueInvoices) { · {{ x.overdueInvoices }} overdue }</span></div>
        </a>
      </div>

      @if (x.pendingRequests) {
        <a class="alert-inline info" routerLink="/portal/requests"><i class="fa-solid fa-hourglass-half"></i>
          {{ x.pendingRequests }} request{{ x.pendingRequests === 1 ? ' is' : 's are' }} waiting for the valuer to accept.</a>
      }

      <div class="cols">
        <section class="card list-card">
          <div class="card-head"><h3>Recently sent reports</h3><a class="sub" routerLink="/portal/cases" [queryParams]="{ show: 'Done' }">All</a></div>
          @if (x.recentReports.length) {
            <div class="list">
              @for (c of x.recentReports; track c.id) {
                <a class="row" [routerLink]="['/portal/cases', c.id]">
                  <div class="main">
                    <div class="l1"><span class="num">{{ c.number }}</span>@if (c.bankReference) { <span class="small muted">{{ c.bankReference }}</span> }</div>
                    <b>{{ c.applicantName }}</b>
                    <span class="small muted">{{ c.propertySummary }}</span>
                  </div>
                  <div class="val"><span class="badge b-ok"><i class="fa-solid fa-file-pdf"></i> Report</span>
                    <span class="small muted">{{ c.submittedAt ? date(c.submittedAt) : '' }}</span></div>
                </a>
              }
            </div>
          } @else { <p class="small muted none">No reports sent yet.</p> }
        </section>

        <section class="card list-card">
          <div class="card-head"><h3>In progress</h3><a class="sub" routerLink="/portal/cases">All open</a></div>
          @if (x.upcoming.length) {
            <div class="list">
              @for (c of x.upcoming; track c.id) {
                <a class="row" [routerLink]="['/portal/cases', c.id]">
                  <div class="main">
                    <div class="l1"><span class="num">{{ c.number }}</span><span class="badge" [class]="st(c.status).badge">{{ st(c.status).label }}</span></div>
                    <b>{{ c.applicantName }}</b>
                    <span class="small muted">
                      @if (c.siteVisitAt && c.status === 'SiteVisitScheduled') { Visit {{ date(c.siteVisitAt) }} · {{ c.valuerName }} } @else { {{ c.valuerName }} }
                    </span>
                  </div>
                  <div class="val"><span class="small" [class.warn]="c.overdue" [class.muted]="!c.overdue">Due {{ date(c.dueDate) }}</span></div>
                </a>
              }
            </div>
          } @else { <p class="small muted none">Nothing in progress.</p> }
        </section>
      </div>

      <p class="small muted foot">
        Questions about a case? Contact {{ x.me.firmName }}@if (x.me.firmPhone) { · {{ x.me.firmPhone }} }@if (x.me.firmEmail) { · {{ x.me.firmEmail }} }
      </p>
    } @else {
      <div class="muted"><i class="fa-solid fa-spinner fa-spin"></i> Loading…</div>
    }

    @if (raising()) {
      <vp-portal-request-dialog [branches]="s()?.me?.branches ?? []" (saved)="raised()" (closed)="raising.set(false)" />
    }
  `,
  styleUrl: './portal-page.scss',
  styles: `
    .link-stat { border: 1px solid var(--line); color: inherit; text-decoration: none; }
    .link-stat:hover { border-color: var(--brand); }
    a.alert-inline { text-decoration: none; }
    .cols { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 16px; align-items: start; }
    @media (max-width: 991px) { .cols { grid-template-columns: minmax(0, 1fr); } }
    .card-head { display: flex; align-items: baseline; justify-content: space-between; }
    .sub { font-size: 13px; font-weight: 600; color: var(--brand); text-decoration: none; }
    .foot { margin: 0; }
  `,
})
export class PortalOverview implements OnInit {
  private readonly api = inject(PortalApi);
  private readonly router = inject(Router);
  protected readonly s = signal<PortalSummary | null>(null);
  protected readonly error = signal<string | null>(null);
  protected readonly raising = signal(false);
  protected readonly money = money;
  protected readonly date = shortDate;
  protected readonly st = portalStatus;

  ngOnInit(): void {
    void this.load();
  }

  protected async load(): Promise<void> {
    this.error.set(null);
    try {
      this.s.set(await firstValueFrom(this.api.summary()));
    } catch (e) {
      this.error.set(toProblem(e).message);
    }
  }

  protected raised(): void {
    this.raising.set(false);
    void this.router.navigate(['/portal/requests']);
  }
}
