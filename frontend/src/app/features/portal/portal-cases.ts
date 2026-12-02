import { Component, computed, inject, OnInit, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { toProblem } from '../../core/api/problem';
import { AuthService } from '../../core/auth/auth.service';
import { Pager } from '../../shared/pager';
import { caseTypeLabel, shortDate } from '../assignments/assignments.api';
import { PortalApi, PortalCaseItem, PortalCaseShow, portalStatus } from './portal.api';

@Component({
  selector: 'vp-portal-cases',
  imports: [RouterLink, Pager],
  template: `
    <div class="page-head">
      <div><h2>Cases</h2><p>Every valuation for your {{ branchWord() }}, from request to signed report.</p></div>
    </div>

    <div class="card list-card">
      <div class="toolbar">
        <div class="search">
          <i class="fa-solid fa-magnifying-glass"></i>
          <input type="search" placeholder="Search case no., loan reference, applicant, address" aria-label="Search cases"
            [value]="search()" (input)="onSearch($any($event.target).value)" />
        </div>
        <div class="chips" role="group" aria-label="Show">
          @for (o of shows; track o.value) {
            <button type="button" class="chip" [class.on]="show() === o.value" (click)="setShow(o.value)">{{ o.label }}</button>
          }
        </div>
        @if (loading()) { <i class="fa-solid fa-spinner fa-spin muted"></i> }
      </div>

      @if (error()) {
        <div class="empty"><i class="fa-solid fa-triangle-exclamation"></i><b>Could not load cases</b><span>{{ error() }}</span>
          <button class="btn btn-soft btn-sm" type="button" (click)="load()">Try again</button></div>
      } @else if (!items().length && !loading()) {
        <div class="empty"><i class="fa-solid fa-folder-open"></i><b>No cases here</b>
          <span>{{ search() ? 'Nothing matches that search.' : show() === 'Open' ? 'No case is in progress right now.' : 'No cases yet.' }}</span></div>
      } @else {
        <div class="list">
          @for (c of items(); track c.id) {
            <a class="row" [routerLink]="['/portal/cases', c.id]">
              <div class="main">
                <div class="l1">
                  <span class="num">{{ c.number }}</span>
                  <span class="badge" [class]="st(c.status).badge"><i class="fa-solid" [class]="st(c.status).icon"></i> {{ st(c.status).label }}</span>
                  @if (c.caseType !== 'Valuation') { <span class="badge b-gray">{{ caseType(c.caseType) }}</span> }
                  @if (c.bankReference) { <span class="small muted">Ref {{ c.bankReference }}</span> }
                </div>
                <b>{{ c.applicantName }}</b>
                <span class="small muted">{{ c.propertySummary }}@if (c.branchName && !bankUserBranch()) { · {{ c.branchName }} }</span>
              </div>
              <div class="val">
                @if (c.hasReport) {
                  <span class="badge b-ok"><i class="fa-solid fa-file-pdf"></i> Report</span>
                  <span class="small muted">Sent {{ c.submittedAt ? date(c.submittedAt) : '' }}</span>
                } @else if (c.status !== 'Cancelled') {
                  <span class="small" [class.warn]="c.overdue" [class.muted]="!c.overdue">Due {{ date(c.dueDate) }}</span>
                  <span class="small muted">{{ c.valuerName }}@if (c.siteVisitAt && c.status === 'SiteVisitScheduled') { · visit {{ date(c.siteVisitAt) }} }</span>
                }
              </div>
            </a>
          }
        </div>
        <vp-pager [page]="page()" [pages]="pages()" [range]="range()" (goTo)="goTo($event)" />
      }
    </div>
  `,
  styleUrl: './portal-page.scss',
})
export class PortalCases implements OnInit {
  private readonly api = inject(PortalApi);
  private readonly auth = inject(AuthService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly pageSize = 20;

  protected readonly shows: { value: PortalCaseShow; label: string }[] = [
    { value: 'Open', label: 'In progress' },
    { value: 'Done', label: 'Report sent' },
    { value: 'All', label: 'All' },
  ];
  protected readonly show = signal<PortalCaseShow>('Open');
  protected readonly search = signal('');
  protected readonly page = signal(1);
  protected readonly items = signal<PortalCaseItem[]>([]);
  protected readonly total = signal(0);
  protected readonly loading = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly pages = computed(() => Math.max(1, Math.ceil(this.total() / this.pageSize)));
  protected readonly range = computed(() => {
    const from = (this.page() - 1) * this.pageSize + 1;
    return this.total() ? `${from}–${Math.min(from + this.pageSize - 1, this.total())} of ${this.total()}` : '0';
  });
  /** Branch users only see their branch, so the branch name is left off each row. */
  protected readonly bankUserBranch = computed(() => !!this.auth.user()?.bank?.branchId);
  protected readonly branchWord = computed(() => (this.bankUserBranch() ? 'branch' : 'bank'));
  protected readonly st = portalStatus;
  protected readonly date = shortDate;
  protected readonly caseType = caseTypeLabel;
  private timer?: ReturnType<typeof setTimeout>;

  ngOnInit(): void {
    const s = this.route.snapshot.queryParamMap.get('show');
    if (s === 'Done' || s === 'All') this.show.set(s);
    void this.load();
  }

  protected setShow(s: PortalCaseShow): void {
    this.show.set(s);
    this.page.set(1);
    void this.router.navigate([], { queryParams: { show: s === 'Open' ? null : s }, replaceUrl: true });
    void this.load();
  }

  protected onSearch(v: string): void {
    this.search.set(v);
    clearTimeout(this.timer);
    this.timer = setTimeout(() => {
      this.page.set(1);
      void this.load();
    }, 300);
  }

  protected goTo(p: number): void {
    this.page.set(p);
    void this.load();
  }

  protected async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      const r = await firstValueFrom(this.api.cases(this.show(), this.search(), this.page(), this.pageSize));
      this.items.set(r.items);
      this.total.set(r.total);
    } catch (e) {
      this.error.set(toProblem(e).message);
    } finally {
      this.loading.set(false);
    }
  }
}
