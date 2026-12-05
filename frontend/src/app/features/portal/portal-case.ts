import { Component, computed, inject, OnInit, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { toProblem } from '../../core/api/problem';
import { AssignmentStatus, caseTypeLabel, shortDate } from '../assignments/assignments.api';
import { money } from '../billing/billing.api';
import { saveBlob } from '../photos/photos.api';
import { openBlob, PortalApi, PortalCaseDetail, PortalReport, portalStatus } from './portal.api';

@Component({
  selector: 'vp-portal-case',
  imports: [RouterLink],
  template: `
    <a class="back small" routerLink="/portal/cases"><i class="fa-solid fa-arrow-left"></i> Cases</a>

    @if (error()) {
      <div class="card empty"><i class="fa-solid fa-triangle-exclamation"></i><b>Could not open this case</b><span>{{ error() }}</span></div>
    } @else if (d(); as x) {
      <div class="page-head">
        <div>
          <h2>{{ x.case.applicantName }}</h2>
          <p>
            <span class="num">{{ x.case.number }}</span>
            @if (x.case.bankReference) { · Ref {{ x.case.bankReference }} }
            @if (x.requestNumber) { · Request {{ x.requestNumber }} }
          </p>
        </div>
        <span class="badge lg" [class]="st(x.case.status).badge"><i class="fa-solid" [class]="st(x.case.status).icon"></i> {{ st(x.case.status).label }}</span>
      </div>

      @if (x.case.status !== 'Cancelled') {
        <ol class="card steps" aria-label="Progress">
          @for (s of steps(); track s.status) {
            <li [class.done]="s.done" [class.now]="s.now">
              <span class="dot">@if (s.done) { <i class="fa-solid fa-check"></i> }</span>
              <b>{{ st(s.status).label }}</b>
              <span class="small muted">{{ s.at ? date(s.at) : '' }}</span>
            </li>
          }
        </ol>
      }

      <div class="cols">
        <div class="stack">
          <section class="card">
            <div class="card-head"><h3>Signed report</h3></div>
            <div class="card-pad">
              @if (x.reports.length) {
                @for (r of x.reports; track r.fileId) {
                  <div class="rep">
                    <span class="ic b-danger"><i class="fa-solid fa-file-pdf"></i></span>
                    <div class="grow">
                      <b>Valuation report{{ x.reports.length > 1 ? ' #' + r.number : '' }}</b>
                      <span class="small muted block">{{ date(r.generatedAt) }}@if (r.signedByName) { · signed by {{ r.signedByName }} }</span>
                      @if (r.digitallySignedBy) {
                        <span class="small block dsc"><i class="fa-solid fa-certificate"></i> Digitally signed (DSC) by {{ r.digitallySignedBy }}: open in Adobe Reader to verify</span>
                      }
                      @if (r.fairMarketValue) { <span class="small block">Fair market value <b class="tnum">{{ money(r.fairMarketValue) }}</b></span> }
                    </div>
                    <button class="btn btn-soft btn-sm" type="button" [disabled]="busy() === r.fileId" (click)="view(r)"><i class="fa-solid fa-eye"></i> View</button>
                    <button class="btn btn-ghost btn-sm" type="button" [disabled]="busy() === r.fileId" (click)="download(r)" aria-label="Download report"><i class="fa-solid fa-download"></i></button>
                  </div>
                }
              } @else if (x.case.status === 'Cancelled') {
                <p class="small muted m0">This case was cancelled.</p>
              } @else {
                <p class="small muted m0">The signed report appears here as soon as it is sent. You'll get a notification too.</p>
              }
            </div>
          </section>

          <section class="card">
            <div class="card-head"><h3>Details</h3></div>
            <dl class="card-pad kv">
              <dt>Property</dt><dd>{{ x.case.propertySummary }}</dd>
              <dt>Case type</dt><dd>{{ caseType(x.case.caseType) }}</dd>
              @if (x.purpose) { <dt>Purpose</dt><dd>{{ x.purpose }}</dd> }
              @if (x.case.branchName) { <dt>Branch</dt><dd>{{ x.case.branchName }}</dd> }
              <dt>Valuer</dt><dd>{{ x.case.valuerName }}</dd>
              @if (x.case.siteVisitAt) { <dt>Site visit</dt><dd>{{ dateTime(x.case.siteVisitAt) }}</dd> }
              <dt>Due date</dt><dd [class.warn]="x.case.overdue">{{ date(x.case.dueDate) }}@if (x.case.overdue) { · past due }</dd>
              <dt>Opened</dt><dd>{{ date(x.case.createdAt) }}</dd>
            </dl>
          </section>
        </div>

        <section class="card">
          <div class="card-head"><h3>Timeline</h3></div>
          <ul class="card-pad tl">
            @for (e of events(); track $index) {
              <li><span class="pin"></span><b>{{ e.title }}</b><span class="small muted block">{{ dateTime(e.at) }}</span></li>
            }
          </ul>
        </section>
      </div>
    } @else {
      <div class="muted"><i class="fa-solid fa-spinner fa-spin"></i> Loading…</div>
    }
  `,
  styleUrl: './portal-page.scss',
  styles: `
    .back { display: inline-flex; align-items: center; gap: 6px; color: var(--muted); text-decoration: none; font-weight: 600; }
    .back:hover { color: var(--brand); }
    .page-head { display: flex; align-items: flex-start; justify-content: space-between; gap: 12px; flex-wrap: wrap; }
    .page-head p { margin: 4px 0 0; }
    .badge.lg { font-size: 13px; padding: 6px 12px; }
    .steps { display: flex; margin: 0; padding: 18px 12px; list-style: none; overflow-x: auto; }
    .steps li { position: relative; flex: 1 0 110px; display: flex; flex-direction: column; align-items: center; gap: 4px; text-align: center; padding: 0 6px; }
    .steps li::before { content: ''; position: absolute; top: 12px; left: -50%; width: 100%; height: 2px; background: var(--line); z-index: 0; }
    .steps li:first-child::before { display: none; }
    .steps li.done::before, .steps li.now::before { background: var(--ok); }
    .steps .dot { position: relative; z-index: 1; display: grid; place-items: center; width: 26px; height: 26px; border-radius: 50%;
      background: var(--card); border: 2px solid var(--line); color: #fff; font-size: 11px; }
    .steps .done .dot { background: var(--ok); border-color: var(--ok); }
    .steps .now .dot { border-color: var(--brand); box-shadow: 0 0 0 4px var(--brand-soft); }
    .steps b { font-size: 12.5px; }
    .steps li:not(.done):not(.now) b { color: var(--muted); font-weight: 600; }
    .cols { display: grid; grid-template-columns: minmax(0, 1.4fr) minmax(0, 1fr); gap: 16px; align-items: start; }
    @media (max-width: 991px) { .cols { grid-template-columns: minmax(0, 1fr); } }
    .stack { display: flex; flex-direction: column; gap: 16px; }
    .rep { display: flex; align-items: center; gap: 12px; padding: 10px 0; border-bottom: 1px solid var(--line-2); }
    .rep:last-child { border-bottom: 0; }
    .rep .ic { display: grid; place-items: center; flex: none; width: 40px; height: 40px; border-radius: 10px; font-size: 17px; }
    .grow { flex: 1; min-width: 0; }
    .dsc { color: var(--ok); font-weight: 600; }
    .m0 { margin: 0; }
    .kv { display: grid; grid-template-columns: 120px minmax(0, 1fr); gap: 8px 14px; margin: 0; font-size: 14px; }
    .kv dt { color: var(--muted); }
    .kv dd { margin: 0; }
    .tl { margin: 0; list-style: none; }
    .tl li { position: relative; padding: 0 0 16px 22px; font-size: 13.5px; }
    .tl li::before { content: ''; position: absolute; left: 5px; top: 14px; bottom: 0; width: 2px; background: var(--line-2); }
    .tl li:last-child::before { display: none; }
    .tl .pin { position: absolute; left: 0; top: 4px; width: 12px; height: 12px; border-radius: 50%; background: var(--brand-soft); border: 2px solid var(--brand); }
    @media (max-width: 599px) { .kv { grid-template-columns: minmax(0, 1fr); } .kv dd { margin-bottom: 6px; } }
  `,
})
export class PortalCase implements OnInit {
  private readonly api = inject(PortalApi);
  private readonly route = inject(ActivatedRoute);
  protected readonly d = signal<PortalCaseDetail | null>(null);
  protected readonly error = signal<string | null>(null);
  protected readonly busy = signal<string | null>(null);
  protected readonly st = portalStatus;
  protected readonly date = shortDate;
  protected readonly money = money;
  protected readonly caseType = caseTypeLabel;

  /** Newest first. */
  protected readonly events = computed(() => [...(this.d()?.events ?? [])].reverse());

  /** Stages up to "Report sent"; the one the case is at is highlighted. */
  protected readonly steps = computed(() => {
    const x = this.d();
    if (!x) return [];
    const at: AssignmentStatus = x.case.status === 'InvoiceGenerated' ? 'Submitted' : x.case.status;
    const list = x.steps.filter((s) => s.status !== 'InvoiceGenerated');
    const idx = list.findIndex((s) => s.status === at);
    return list.map((s, i) => ({ ...s, done: i < idx || (i === idx && at === 'Submitted'), now: i === idx && at !== 'Submitted' }));
  });

  async ngOnInit(): Promise<void> {
    try {
      this.d.set(await firstValueFrom(this.api.case(this.route.snapshot.paramMap.get('id')!)));
    } catch (e) {
      this.error.set(toProblem(e).message);
    }
  }

  protected dateTime(iso: string): string {
    return new Date(iso).toLocaleString('en-IN', { day: 'numeric', month: 'short', year: 'numeric', hour: 'numeric', minute: '2-digit' });
  }

  private fileName(r: PortalReport): string {
    return `${this.d()!.case.number.replace(/[^\w-]+/g, '-')}-report${r.number > 1 ? '-' + r.number : ''}.pdf`;
  }

  protected async view(r: PortalReport): Promise<void> {
    await this.fetch(r, (b) => openBlob(b, this.fileName(r)));
  }

  protected async download(r: PortalReport): Promise<void> {
    await this.fetch(r, (b) => saveBlob(b, this.fileName(r)), true);
  }

  private async fetch(r: PortalReport, use: (b: Blob) => void, download = false): Promise<void> {
    this.busy.set(r.fileId);
    try {
      use(await firstValueFrom(this.api.report(r.fileId, download)));
    } catch (e) {
      alert(toProblem(e).message);
    } finally {
      this.busy.set(null);
    }
  }
}
