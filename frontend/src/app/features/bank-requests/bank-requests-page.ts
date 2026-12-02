import { HttpClient, HttpParams } from '@angular/common/http';
import { Component, computed, inject, OnInit, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom, Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import { toProblem } from '../../core/api/problem';
import { Dialog } from '../../core/ui/dialog';
import { TabItem, Tabs } from '../../shared/tabs';
import { AssignmentFormDialog, AssignmentPreset } from '../assignments/assignment-form-dialog';
import { AssignmentDetail, caseTypeLabel, SaveAssignment, shortDate } from '../assignments/assignments.api';
import { propertyType } from '../properties/properties.api';
import { BankRequestItem, BankRequestStatus } from '../portal/portal.api';

interface BankRequestList {
  counts: { pending: number; accepted: number; declined: number; withdrawn: number };
  items: BankRequestItem[];
}

/** Valuations banks asked for in the bank portal. Accepting opens the usual new-case form, prefilled. */
@Component({
  selector: 'vp-bank-requests-page',
  imports: [RouterLink, Tabs, Dialog, AssignmentFormDialog],
  template: `
    <div class="page-head">
      <div><h2>Bank Requests</h2><p>Valuations requested by bank staff in the bank portal. Accept one to open a case and assign a valuer, or decline with a reason.</p></div>
    </div>

    <div class="card list-card">
      <vp-tabs [tabs]="tabs()" [value]="status()" (valueChange)="setStatus($any($event))" />
      <div class="toolbar">
        <div class="search">
          <i class="fa-solid fa-magnifying-glass"></i>
          <input type="search" placeholder="Search request no., applicant, address, loan reference, raised by" aria-label="Search requests"
            (input)="onSearch($any($event.target).value)" />
        </div>
        @if (loading()) { <i class="fa-solid fa-spinner fa-spin muted"></i> }
      </div>

      @if (error()) {
        <div class="empty"><i class="fa-solid fa-triangle-exclamation"></i><b>Could not load requests</b><span>{{ error() }}</span>
          <button class="btn btn-soft btn-sm" type="button" (click)="load()">Try again</button></div>
      } @else if (!items().length && !loading()) {
        <div class="empty"><i class="fa-solid fa-inbox"></i><b>{{ status() === 'Pending' ? 'No requests waiting' : 'Nothing here' }}</b>
          <span>Bank users raise requests from the bank portal. Link a user to a bank under Users (role "Bank User").</span></div>
      } @else {
        <div class="list">
          @for (r of items(); track r.id) {
            <div class="row" [class.hl]="r.id === highlight()">
              <div class="main">
                <div class="l1">
                  <span class="bank" [style.background]="r.bankColor">{{ r.bankShortCode }}</span>
                  <span class="num">{{ r.number }}</span>
                  @if (r.caseType !== 'Valuation') { <span class="badge b-gray">{{ caseType(r.caseType) }}</span> }
                  @if (r.neededBy) { <span class="small" [class.warn]="r.status === 'Pending' && r.neededBy < todayIso">Needed by {{ date(r.neededBy) }}</span> }
                </div>
                <b>{{ r.applicantName }}@if (r.applicantPhone) { <span class="small muted"> · {{ r.applicantPhone }}</span> }</b>
                <span class="small">{{ address(r) }}</span>
                <span class="small muted">
                  {{ r.raisedByName }}@if (r.branchName) { · {{ r.branchName }} } · {{ date(r.raisedAt) }}
                  @if (r.purpose) { · {{ r.purpose }} }@if (r.bankReference) { · Ref {{ r.bankReference }} }
                </span>
                @if (r.contactName || r.contactPhone) {
                  <span class="small muted"><i class="fa-solid fa-phone"></i> Site contact: {{ r.contactName }} {{ r.contactPhone }}</span>
                }
                @if (r.remarks) { <span class="note small">{{ r.remarks }}</span> }
                @if (r.status === 'Declined' && r.declineReason) { <span class="note small bad">Declined: {{ r.declineReason }}</span> }
              </div>
              <div class="val">
                @switch (r.status) {
                  @case ('Pending') {
                    <span class="acts">
                      <button class="btn btn-ghost btn-sm" type="button" (click)="startDecline(r)">Decline</button>
                      <button class="btn btn-pri btn-sm" type="button" (click)="accepting.set(r)"><i class="fa-solid fa-check"></i> Accept</button>
                    </span>
                  }
                  @case ('Accepted') {
                    @if (r.assignmentId) { <a class="btn btn-soft btn-sm" [routerLink]="['/assignments', r.assignmentId]">{{ r.assignmentNumber }} <i class="fa-solid fa-arrow-right"></i></a> }
                    <span class="small muted">{{ r.decidedByName }} · {{ r.decidedAt ? date(r.decidedAt) : '' }}</span>
                  }
                  @default {
                    <span class="small muted">{{ r.status === 'Withdrawn' ? 'Withdrawn by the bank' : r.decidedByName }} · {{ r.decidedAt ? date(r.decidedAt) : '' }}</span>
                  }
                }
              </div>
            </div>
          }
        </div>
      }
    </div>

    @if (acceptPreset(); as p) {
      <vp-assignment-form-dialog [preset]="p" (saved)="accepted($event)" (closed)="accepting.set(null)" />
    }

    @if (declining(); as r) {
      <vp-dialog title="Decline request" [subtitle]="r.number + ' · ' + r.applicantName" icon="fa-circle-xmark" tone="b-danger" size="sm" (closed)="declining.set(null)">
        <form id="declineForm" (ngSubmit)="decline(r)">
          <div class="fld" [class.invalid]="!!declineError()">
            <label for="dreason">Reason <span class="req">*</span></label>
            <textarea id="dreason" rows="3" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
              placeholder="e.g. Property is outside our area; please assign another panel valuer."></textarea>
            @if (declineError()) { <span class="err">{{ declineError() }}</span> }
            @else { <span class="hint">{{ r.raisedByName }} sees this in the bank portal and gets a notification.</span> }
          </div>
        </form>
        <ng-container footer>
          <button class="btn btn-ghost" type="button" (click)="declining.set(null)">Cancel</button>
          <button class="btn btn-danger" type="submit" form="declineForm" [disabled]="busy()">
            <i class="fa-solid" [class]="busy() ? 'fa-spinner fa-spin' : 'fa-circle-xmark'"></i> Decline
          </button>
        </ng-container>
      </vp-dialog>
    }
  `,
  styleUrl: '../portal/portal-page.scss',
  styles: `
    .bank { flex: none; padding: 2px 7px; border-radius: 6px; color: #fff; font-size: 11px; font-weight: 700; }
    .row { align-items: flex-start; }
    .row.hl { background: var(--brand-soft); }
    .main > .note { white-space: normal; margin-top: 4px; padding: 6px 10px; border-radius: 8px; background: var(--bg-2); color: var(--ink-2); }
    .main > .note.bad { background: var(--danger-soft); color: var(--danger); }
    .acts { display: flex; gap: 6px; }
    .err { font-size: 12px; color: var(--danger); }
  `,
})
export class BankRequestsPage implements OnInit {
  private readonly http = inject(HttpClient);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly base = `${environment.apiUrl}/api/bank-requests`;

  protected readonly status = signal<BankRequestStatus>('Pending');
  protected readonly search = signal('');
  protected readonly data = signal<BankRequestList | null>(null);
  protected readonly items = computed(() => this.data()?.items ?? []);
  protected readonly loading = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly highlight = signal<string | null>(null);
  protected readonly accepting = signal<BankRequestItem | null>(null);
  protected readonly acceptPreset = computed(() => {
    const r = this.accepting();
    return r ? this.preset(r) : null;
  });
  protected readonly declining = signal<BankRequestItem | null>(null);
  protected readonly reason = signal('');
  protected readonly declineError = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly date = shortDate;
  protected readonly caseType = caseTypeLabel;
  protected readonly todayIso = new Date(Date.now() + 5.5 * 3600_000).toISOString().slice(0, 10);
  private timer?: ReturnType<typeof setTimeout>;

  protected readonly tabs = computed<TabItem[]>(() => {
    const c = this.data()?.counts;
    return [
      { value: 'Pending', label: 'Waiting', icon: 'fa-hourglass-half', count: c?.pending ?? null },
      { value: 'Accepted', label: 'Accepted', icon: 'fa-circle-check', count: c?.accepted ?? null },
      { value: 'Declined', label: 'Declined', icon: 'fa-circle-xmark', count: c?.declined ?? null },
      { value: 'Withdrawn', label: 'Withdrawn', icon: 'fa-rotate-left', count: c?.withdrawn ?? null },
    ];
  });

  async ngOnInit(): Promise<void> {
    const open = this.route.snapshot.queryParamMap.get('open');
    if (open) {
      // From a notification: show the request on its tab, highlighted.
      try {
        const r = await firstValueFrom(this.http.get<BankRequestItem>(`${this.base}/${open}`));
        this.status.set(r.status);
        this.highlight.set(r.id);
      } catch {
        /* removed or not visible: just show the inbox */
      }
    }
    await this.load();
  }

  protected setStatus(s: BankRequestStatus): void {
    this.status.set(s);
    this.highlight.set(null);
    void this.router.navigate([], { queryParams: { open: null }, replaceUrl: true });
    void this.load();
  }

  protected onSearch(v: string): void {
    this.search.set(v);
    clearTimeout(this.timer);
    this.timer = setTimeout(() => void this.load(), 300);
  }

  protected async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      let params = new HttpParams().set('status', this.status());
      if (this.search().trim()) params = params.set('search', this.search().trim());
      this.data.set(await firstValueFrom(this.http.get<BankRequestList>(this.base, { params })));
    } catch (e) {
      this.error.set(toProblem(e).message);
    } finally {
      this.loading.set(false);
    }
  }

  protected address(r: BankRequestItem): string {
    const type = r.propertyType ? propertyType(r.propertyType).label + ', ' : '';
    return type + [r.propertyAddress, r.city, r.pincode].filter((x) => !!x).join(', ');
  }

  private preset(r: BankRequestItem): AssignmentPreset {
    const notes = [
      r.contactName || r.contactPhone ? `Site contact: ${[r.contactName, r.contactPhone].filter(Boolean).join(' ')}` : null,
      r.remarks,
    ].filter(Boolean).join('\n');
    return {
      title: 'Accept request',
      subtitle: `${r.number} from ${r.bankShortCode}${r.branchName ? ' · ' + r.branchName : ''}: choose the valuer and fee`,
      saveLabel: 'Accept & create case',
      bankId: r.bankId,
      branchId: r.branchId,
      bankReference: r.bankReference,
      purpose: r.purpose,
      caseType: r.caseType,
      applicantName: r.applicantName,
      applicantPhone: r.applicantPhone,
      propertySummary: this.address(r),
      dueDate: r.neededBy,
      remarks: notes || null,
      submit: (body: SaveAssignment): Observable<AssignmentDetail> => this.http.post<AssignmentDetail>(`${this.base}/${r.id}/accept`, body),
    };
  }

  protected accepted(d: AssignmentDetail): void {
    this.accepting.set(null);
    void this.router.navigate(['/assignments', d.assignment.id]);
  }

  protected startDecline(r: BankRequestItem): void {
    this.reason.set('');
    this.declineError.set(null);
    this.declining.set(r);
  }

  protected async decline(r: BankRequestItem): Promise<void> {
    if (!this.reason().trim()) {
      this.declineError.set('Say why, so the bank knows what to do next.');
      return;
    }
    this.busy.set(true);
    try {
      await firstValueFrom(this.http.post(`${this.base}/${r.id}/decline`, { reason: this.reason().trim() }));
      this.declining.set(null);
      await this.load();
    } catch (e) {
      const p = toProblem(e);
      this.declineError.set(p.fields['reason'] ?? p.message);
    } finally {
      this.busy.set(false);
    }
  }
}
