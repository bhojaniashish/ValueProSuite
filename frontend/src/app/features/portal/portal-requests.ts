import { Component, computed, inject, OnInit, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { toProblem } from '../../core/api/problem';
import { caseTypeLabel, shortDate } from '../assignments/assignments.api';
import { BankRequestItem, BankRequestStatus, PortalApi, PortalBranch, REQUEST_STATUS } from './portal.api';
import { PortalRequestDialog } from './request-dialog';

@Component({
  selector: 'vp-portal-requests',
  imports: [RouterLink, PortalRequestDialog],
  template: `
    <div class="page-head">
      <div><h2>Requests</h2><p>Ask for a new valuation. The valuer's office accepts it and assigns a valuer, or tells you why not.</p></div>
      <button class="btn btn-pri" type="button" (click)="raising.set(true)"><i class="fa-solid fa-paper-plane"></i> Request a valuation</button>
    </div>

    <div class="card list-card">
      <div class="toolbar">
        <div class="chips" role="group" aria-label="Show">
          @for (f of filters(); track f.value) {
            <button type="button" class="chip" [class.on]="filter() === f.value" (click)="filter.set(f.value)">{{ f.label }} · {{ f.count }}</button>
          }
        </div>
        @if (loading()) { <i class="fa-solid fa-spinner fa-spin muted"></i> }
      </div>

      @if (error()) {
        <div class="empty"><i class="fa-solid fa-triangle-exclamation"></i><b>Could not load requests</b><span>{{ error() }}</span>
          <button class="btn btn-soft btn-sm" type="button" (click)="load()">Try again</button></div>
      } @else if (!shown().length && !loading()) {
        <div class="empty"><i class="fa-solid fa-paper-plane"></i><b>No requests here</b>
          <span>Use "Request a valuation" to send the details of a new case.</span></div>
      } @else {
        <div class="list">
          @for (r of shown(); track r.id) {
            <div class="row">
              <div class="main">
                <div class="l1">
                  <span class="num">{{ r.number }}</span>
                  <span class="badge" [class]="meta[r.status].badge"><i class="fa-solid" [class]="meta[r.status].icon"></i> {{ meta[r.status].label }}</span>
                  @if (r.caseType !== 'Valuation') { <span class="badge b-gray">{{ caseType(r.caseType) }}</span> }
                  @if (r.bankReference) { <span class="small muted">Ref {{ r.bankReference }}</span> }
                </div>
                <b>{{ r.applicantName }}</b>
                <span class="small muted">{{ r.propertyAddress }}{{ r.city ? ', ' + r.city : '' }}</span>
                <span class="small muted">Raised by {{ r.raisedByName }} · {{ date(r.raisedAt) }}@if (r.branchName) { · {{ r.branchName }} }@if (r.neededBy) { · needed by {{ date(r.neededBy) }} }</span>
                @if (r.status === 'Declined' && r.declineReason) {
                  <span class="reason"><i class="fa-solid fa-comment"></i> {{ r.declineReason }}</span>
                }
              </div>
              <div class="val">
                @if (r.status === 'Accepted' && r.assignmentId) {
                  <a class="btn btn-soft btn-sm" [routerLink]="['/portal/cases', r.assignmentId]">Case {{ r.assignmentNumber }} <i class="fa-solid fa-arrow-right"></i></a>
                } @else if (r.status === 'Pending') {
                  @if (confirming() === r.id) {
                    <span class="small">Withdraw this request?</span>
                    <span class="acts">
                      <button class="btn btn-ghost btn-sm" type="button" (click)="confirming.set(null)">Keep</button>
                      <button class="btn btn-danger btn-sm" type="button" [disabled]="busy()" (click)="withdraw(r)">Withdraw</button>
                    </span>
                  } @else {
                    <button class="btn btn-ghost btn-sm" type="button" (click)="confirming.set(r.id)"><i class="fa-solid fa-rotate-left"></i> Withdraw</button>
                  }
                } @else if (r.decidedAt) {
                  <span class="small muted">{{ date(r.decidedAt) }}</span>
                }
              </div>
            </div>
          }
        </div>
      }
    </div>

    @if (raising()) {
      <vp-portal-request-dialog [branches]="branches()" (saved)="raised($event)" (closed)="raising.set(false)" />
    }
  `,
  styleUrl: './portal-page.scss',
  styles: `
    .main > .reason { white-space: normal; margin-top: 4px; padding: 6px 10px; border-radius: 8px; background: var(--danger-soft); color: var(--danger); font-size: 12.5px; }
    .acts { display: flex; gap: 6px; }
  `,
})
export class PortalRequests implements OnInit {
  private readonly api = inject(PortalApi);
  protected readonly items = signal<BankRequestItem[]>([]);
  protected readonly branches = signal<PortalBranch[]>([]);
  protected readonly filter = signal<BankRequestStatus | ''>('');
  protected readonly loading = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly raising = signal(false);
  protected readonly confirming = signal<string | null>(null);
  protected readonly meta = REQUEST_STATUS;
  protected readonly date = shortDate;
  protected readonly caseType = caseTypeLabel;

  protected readonly shown = computed(() => (this.filter() ? this.items().filter((r) => r.status === this.filter()) : this.items()));
  protected readonly filters = computed(() => {
    const n = (s: BankRequestStatus) => this.items().filter((r) => r.status === s).length;
    return [
      { value: '' as const, label: 'All', count: this.items().length },
      { value: 'Pending' as const, label: 'Waiting', count: n('Pending') },
      { value: 'Accepted' as const, label: 'Accepted', count: n('Accepted') },
      { value: 'Declined' as const, label: 'Declined', count: n('Declined') },
      { value: 'Withdrawn' as const, label: 'Withdrawn', count: n('Withdrawn') },
    ];
  });

  ngOnInit(): void {
    void this.load();
    // Whole-bank users choose a branch on a new request.
    firstValueFrom(this.api.summary()).then((s) => this.branches.set(s.me.branches), () => undefined);
  }

  protected async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      this.items.set(await firstValueFrom(this.api.requests()));
    } catch (e) {
      this.error.set(toProblem(e).message);
    } finally {
      this.loading.set(false);
    }
  }

  protected raised(r: BankRequestItem): void {
    this.raising.set(false);
    this.items.update((list) => [r, ...list]);
    this.filter.set('');
  }

  protected async withdraw(r: BankRequestItem): Promise<void> {
    this.busy.set(true);
    try {
      const updated = await firstValueFrom(this.api.withdraw(r.id));
      this.items.update((list) => list.map((x) => (x.id === r.id ? updated : x)));
      this.confirming.set(null);
    } catch (e) {
      alert(toProblem(e).message);
      void this.load();
    } finally {
      this.busy.set(false);
    }
  }
}
