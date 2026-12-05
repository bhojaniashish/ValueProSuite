import { HttpClient, HttpParams } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import type { AssignmentStatus, CaseType } from '../assignments/assignments.api';
import type { PaymentState } from '../billing/billing.api';
import type { PropertyType } from '../properties/properties.api';
import type { Paged } from '../users/users.api';

export interface PortalBranch { id: string; name: string; city: string | null }

export interface PortalMe {
  firmName: string; firmPhone: string | null; firmEmail: string | null;
  bankId: string; bankName: string; bankShortCode: string; bankColor: string;
  branchId: string | null; branchName: string | null; branches: PortalBranch[];
}

export interface PortalCaseItem {
  id: string; number: string; caseType: CaseType; bankReference: string | null; applicantName: string; propertySummary: string;
  branchName: string | null; status: AssignmentStatus; dueDate: string; overdue: boolean; valuerName: string; siteVisitAt: string | null;
  submittedAt: string | null; hasReport: boolean; createdAt: string;
}

export interface PortalStep { status: AssignmentStatus; at: string | null }
export interface PortalEvent { at: string; title: string }
export interface PortalReport {
  fileId: string; number: number; generatedAt: string; signedByName: string | null; fairMarketValue: number;
  /** Certificate name when the PDF is digitally signed (DSC). */
  digitallySignedBy: string | null;
}

export interface PortalCaseDetail {
  case: PortalCaseItem; purpose: string | null; requestNumber: string | null; steps: PortalStep[]; events: PortalEvent[]; reports: PortalReport[];
}

export type PortalCaseShow = 'Open' | 'Done' | 'All';

export interface PortalInvoice {
  id: string; number: string; invoiceDate: string; dueDate: string; total: number; received: number; tds: number; outstanding: number;
  state: PaymentState; cases: string[];
}
export interface PortalInvoiceList { outstanding: number; overdueCount: number; items: PortalInvoice[] }

export interface PortalSummary {
  me: PortalMe; open: number; dueThisWeek: number; overdue: number; submittedLast30Days: number; pendingRequests: number;
  outstanding: number; overdueInvoices: number; recentReports: PortalCaseItem[]; upcoming: PortalCaseItem[];
}

export type BankRequestStatus = 'Pending' | 'Accepted' | 'Declined' | 'Withdrawn';

export interface BankRequestItem {
  id: string; number: string; status: BankRequestStatus; bankId: string; bankShortCode: string; bankColor: string;
  branchId: string | null; branchName: string | null; raisedByName: string; raisedAt: string; caseType: CaseType; purpose: string | null;
  bankReference: string | null; applicantName: string; applicantPhone: string | null; propertyType: PropertyType | null;
  propertyAddress: string; city: string | null; pincode: string | null; neededBy: string | null; contactName: string | null;
  contactPhone: string | null; remarks: string | null; decidedAt: string | null; decidedByName: string | null; declineReason: string | null;
  assignmentId: string | null; assignmentNumber: string | null;
}

export interface SaveBankRequest {
  branchId: string | null; caseType: CaseType; purpose: string | null; bankReference: string | null; applicantName: string;
  applicantPhone: string | null; propertyType: PropertyType | null; propertyAddress: string; city: string | null; pincode: string | null;
  neededBy: string | null; contactName: string | null; contactPhone: string | null; remarks: string | null;
}

/** Stage names in the bank's words (no internal workflow terms). */
export const PORTAL_STATUS: Record<AssignmentStatus, { label: string; badge: string; icon: string }> = {
  New: { label: 'Received', badge: 'b-gray', icon: 'fa-inbox' },
  SiteVisitScheduled: { label: 'Site visit booked', badge: 'b-info', icon: 'fa-calendar-check' },
  InspectionDone: { label: 'Inspected', badge: 'b-teal', icon: 'fa-clipboard-check' },
  DraftPrepared: { label: 'Report in preparation', badge: 'b-purple', icon: 'fa-file-pen' },
  QualityReview: { label: 'Under review', badge: 'b-warn', icon: 'fa-magnifying-glass' },
  Submitted: { label: 'Report sent', badge: 'b-ok', icon: 'fa-file-signature' },
  InvoiceGenerated: { label: 'Report sent', badge: 'b-ok', icon: 'fa-file-signature' },
  Cancelled: { label: 'Cancelled', badge: 'b-danger', icon: 'fa-ban' },
};
export const portalStatus = (s: AssignmentStatus) => PORTAL_STATUS[s] ?? PORTAL_STATUS.New;

export const REQUEST_STATUS: Record<BankRequestStatus, { label: string; badge: string; icon: string }> = {
  Pending: { label: 'Awaiting acceptance', badge: 'b-warn', icon: 'fa-hourglass-half' },
  Accepted: { label: 'Accepted', badge: 'b-ok', icon: 'fa-circle-check' },
  Declined: { label: 'Declined', badge: 'b-danger', icon: 'fa-circle-xmark' },
  Withdrawn: { label: 'Withdrawn', badge: 'b-gray', icon: 'fa-rotate-left' },
};

@Injectable({ providedIn: 'root' })
export class PortalApi {
  private readonly http = inject(HttpClient);
  private readonly base = `${environment.apiUrl}/api/portal`;

  summary(): Observable<PortalSummary> {
    return this.http.get<PortalSummary>(`${this.base}/summary`);
  }

  cases(show: PortalCaseShow, search: string, page: number, pageSize = 20): Observable<Paged<PortalCaseItem>> {
    let params = new HttpParams().set('show', show).set('page', page).set('pageSize', pageSize);
    if (search.trim()) params = params.set('search', search.trim());
    return this.http.get<Paged<PortalCaseItem>>(`${this.base}/cases`, { params });
  }

  case(id: string): Observable<PortalCaseDetail> {
    return this.http.get<PortalCaseDetail>(`${this.base}/cases/${id}`);
  }

  report(fileId: string, download = false): Observable<Blob> {
    return this.http.get(`${this.base}/reports/${fileId}`, { params: { download }, responseType: 'blob' });
  }

  requests(): Observable<BankRequestItem[]> {
    return this.http.get<BankRequestItem[]>(`${this.base}/requests`);
  }

  raise(body: SaveBankRequest): Observable<BankRequestItem> {
    return this.http.post<BankRequestItem>(`${this.base}/requests`, body);
  }

  withdraw(id: string): Observable<BankRequestItem> {
    return this.http.post<BankRequestItem>(`${this.base}/requests/${id}/withdraw`, {});
  }

  invoices(): Observable<PortalInvoiceList> {
    return this.http.get<PortalInvoiceList>(`${this.base}/invoices`);
  }

  invoicePdf(id: string, download = false): Observable<Blob> {
    return this.http.get(`${this.base}/invoices/${id}/pdf`, { params: { download }, responseType: 'blob' });
  }
}

/** Opens a PDF blob in a new tab (falls back to saving it if pop-ups are blocked). */
export function openBlob(blob: Blob, fileName: string): void {
  const url = URL.createObjectURL(blob);
  const w = window.open(url, '_blank');
  if (!w) Object.assign(document.createElement('a'), { href: url, download: fileName }).click();
  setTimeout(() => URL.revokeObjectURL(url), 60_000);
}
