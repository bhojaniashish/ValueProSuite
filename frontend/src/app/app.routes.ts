import { Routes } from '@angular/router';
import { authGuard, guestGuard, passwordChangedGuard, permissionGuard, portalGuard, staffGuard } from './core/auth/auth.guards';
import { Permission } from './core/auth/auth.models';
import { NAVIGATION } from './layout/navigation';

/** Modules that are built; every other sidebar module shows a placeholder until its phase. */
const BUILT: Record<string, Routes[number]['loadComponent']> = {
  users: () => import('./features/users/users-page').then((m) => m.UsersPage),
  settings: () => import('./features/settings/settings-page').then((m) => m.SettingsPage),
  clients: () => import('./features/clients/clients-page').then((m) => m.ClientsPage),
  banks: () => import('./features/banks/banks-page').then((m) => m.BanksPage),
  properties: () => import('./features/properties/properties-page').then((m) => m.PropertiesPage),
  assignments: () => import('./features/assignments/assignments-page').then((m) => m.AssignmentsPage),
  rates: () => import('./features/rates/rates-page').then((m) => m.RatesPage),
  inspection: () => import('./features/inspections/inspections-page').then((m) => m.InspectionsPage),
  photos: () => import('./features/photos/photos-page').then((m) => m.PhotosPage),
  documents: () => import('./features/documents/documents-page').then((m) => m.DocumentsPage),
  valuation: () => import('./features/valuations/valuations-page').then((m) => m.ValuationsPage),
  reports: () => import('./features/reports/reports-page').then((m) => m.ReportsPage),
  billing: () => import('./features/billing/billing-page').then((m) => m.BillingPage),
  calendar: () => import('./features/calendar/calendar-page').then((m) => m.CalendarPage),
  gis: () => import('./features/gis/gis-page').then((m) => m.GisPage),
  'bank-requests': () => import('./features/bank-requests/bank-requests-page').then((m) => m.BankRequestsPage),
};

const moduleRoutes: Routes = NAVIGATION.flatMap((g) => g.items)
  .filter((i) => i.path !== 'dashboard')
  .map((i) => ({
    path: i.path,
    title: `${i.label} · ValuPro`,
    canActivate: [permissionGuard],
    data: { permission: i.permission, path: i.path },
    loadComponent: BUILT[i.path] ?? (() => import('./shared/module-placeholder').then((m) => m.ModulePlaceholder)),
  }));

export const routes: Routes = [
  {
    path: 'login',
    title: 'Sign in · ValuPro',
    canActivate: [guestGuard],
    loadComponent: () => import('./features/auth/login').then((m) => m.Login),
  },
  {
    path: 'forgot-password',
    title: 'Forgot password · ValuPro',
    canActivate: [guestGuard],
    loadComponent: () => import('./features/auth/forgot-password').then((m) => m.ForgotPassword),
  },
  {
    // Opened from the emailed link; works whether or not someone is signed in on this browser.
    path: 'reset-password',
    title: 'Choose a new password · ValuPro',
    loadComponent: () => import('./features/auth/reset-password').then((m) => m.ResetPassword),
  },
  {
    // Bank staff: their bank's cases, signed reports, requests and invoices.
    path: 'portal',
    canActivate: [authGuard, portalGuard],
    loadComponent: () => import('./features/portal/portal-shell').then((m) => m.PortalShell),
    children: [
      {
        path: 'change-password',
        title: 'Change password · Bank portal',
        loadComponent: () => import('./features/account/change-password').then((m) => m.ChangePassword),
      },
      {
        path: 'security',
        title: 'Sign-in & security · Bank portal',
        loadComponent: () => import('./features/account/security').then((m) => m.SecurityPage),
      },
      {
        path: 'notifications',
        title: 'Notifications · Bank portal',
        loadComponent: () => import('./features/notifications/notifications-page').then((m) => m.NotificationsPage),
      },
      {
        path: '',
        canActivateChild: [passwordChangedGuard],
        children: [
          { path: '', title: 'Overview · Bank portal', loadComponent: () => import('./features/portal/portal-overview').then((m) => m.PortalOverview) },
          { path: 'cases', title: 'Cases · Bank portal', loadComponent: () => import('./features/portal/portal-cases').then((m) => m.PortalCases) },
          { path: 'cases/:id', title: 'Case · Bank portal', loadComponent: () => import('./features/portal/portal-case').then((m) => m.PortalCase) },
          { path: 'requests', title: 'Requests · Bank portal', loadComponent: () => import('./features/portal/portal-requests').then((m) => m.PortalRequests) },
          { path: 'invoices', title: 'Invoices · Bank portal', loadComponent: () => import('./features/portal/portal-invoices').then((m) => m.PortalInvoices) },
        ],
      },
    ],
  },
  {
    path: '',
    canActivate: [authGuard, staffGuard],
    loadComponent: () => import('./layout/shell').then((m) => m.Shell),
    children: [
      {
        path: 'account/signature',
        title: 'My signature · ValuPro',
        loadComponent: () => import('./features/account/my-signature').then((m) => m.MySignaturePage),
      },
      {
        path: 'account/security',
        title: 'Sign-in & security · ValuPro',
        loadComponent: () => import('./features/account/security').then((m) => m.SecurityPage),
      },
      {
        path: 'notifications',
        title: 'Notifications · ValuPro',
        loadComponent: () => import('./features/notifications/notifications-page').then((m) => m.NotificationsPage),
      },
      {
        path: 'change-password',
        title: 'Change password · ValuPro',
        loadComponent: () => import('./features/account/change-password').then((m) => m.ChangePassword),
      },
      {
        path: '',
        canActivateChild: [passwordChangedGuard],
        children: [
          { path: '', pathMatch: 'full', redirectTo: 'dashboard' },
          {
            path: 'dashboard',
            title: 'Dashboard · ValuPro',
            loadComponent: () => import('./features/dashboard/dashboard').then((m) => m.Dashboard),
          },
          {
            path: 'banks/:id',
            title: 'Bank · ValuPro',
            canActivate: [permissionGuard],
            data: { permission: Permission.banksView },
            loadComponent: () => import('./features/banks/bank-detail-page').then((m) => m.BankDetailPage),
          },
          {
            path: 'properties/:id',
            title: 'Property · ValuPro',
            canActivate: [permissionGuard],
            data: { permission: Permission.propertiesView },
            loadComponent: () => import('./features/properties/property-detail-page').then((m) => m.PropertyDetailPage),
          },
          {
            path: 'assignments/:id',
            title: 'Assignment · ValuPro',
            canActivate: [permissionGuard],
            data: { permission: Permission.assignmentsView },
            loadComponent: () => import('./features/assignments/assignment-detail-page').then((m) => m.AssignmentDetailPage),
          },
          {
            path: 'inspection/:id',
            title: 'Site Inspection · ValuPro',
            canActivate: [permissionGuard],
            data: { permission: Permission.inspectionsView },
            loadComponent: () => import('./features/inspections/inspection-page').then((m) => m.InspectionPage),
          },
          {
            path: 'photos/:id',
            title: 'Photos · ValuPro',
            canActivate: [permissionGuard],
            data: { permission: Permission.inspectionsView },
            loadComponent: () => import('./features/photos/case-photos-page').then((m) => m.CasePhotosPage),
          },
          {
            path: 'documents/:id',
            title: 'Documents · ValuPro',
            canActivate: [permissionGuard],
            data: { permission: Permission.assignmentsView },
            loadComponent: () => import('./features/documents/case-documents-page').then((m) => m.CaseDocumentsPage),
          },
          {
            path: 'valuation/:id',
            title: 'Valuation · ValuPro',
            canActivate: [permissionGuard],
            data: { permission: Permission.valuationView },
            loadComponent: () => import('./features/valuations/valuation-page').then((m) => m.ValuationPage),
          },
          {
            path: 'billing/:id',
            title: 'Invoice · ValuPro',
            canActivate: [permissionGuard],
            data: { permission: Permission.billingView },
            loadComponent: () => import('./features/billing/invoice-page').then((m) => m.InvoicePage),
          },
          {
            path: 'settings/report-formats/:id',
            title: 'Report format · ValuPro',
            canActivate: [permissionGuard],
            data: { permission: Permission.settingsView },
            loadComponent: () => import('./features/report-formats/report-format-editor').then((m) => m.ReportFormatEditor),
          },
          {
            path: 'reports/:id',
            title: 'Report · ValuPro',
            canActivate: [permissionGuard],
            data: { permission: Permission.reportsView },
            loadComponent: () => import('./features/reports/report-page').then((m) => m.ReportPage),
          },
          ...moduleRoutes,
          {
            path: 'forbidden',
            title: 'No access · ValuPro',
            loadComponent: () => import('./shared/forbidden').then((m) => m.Forbidden),
          },
        ],
      },
    ],
  },
  { path: '**', redirectTo: '' },
];
