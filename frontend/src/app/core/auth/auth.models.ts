export interface UserProfile {
  id: string;
  email: string;
  fullName: string;
  registrationNo: string | null;
  tenantId: string;
  tenantName: string;
  roles: string[];
  permissions: string[];
  mustChangePassword: boolean;
  /** Set for bank staff, who use the bank portal only. */
  bank: PortalBank | null;
  twoFactorEnabled: boolean;
  /** An admin who hasn't set up two-factor sign-in yet: no access to anything else until they do. */
  mustSetUpTwoFactor: boolean;
}

export interface PortalBank {
  bankId: string; bankName: string; shortCode: string; brandColor: string; branchId: string | null; branchName: string | null;
}

export interface LoginRequest {
  email: string;
  password: string;
}

/** The password step's answer for accounts with two-factor sign-in. */
export interface TwoFactorChallenge {
  twoFactorRequired: true;
  challenge: string;
}

export interface LoginResponse {
  accessToken: string;
  expiresAt: string;
  user: UserProfile;
}

/** Permission keys, mirroring ValuPro.Domain.Security.Permissions on the API. */
export const Permission = {
  dashboardView: 'dashboard.view',
  clientsView: 'clients.view',
  clientsManage: 'clients.manage',
  banksView: 'banks.view',
  banksManage: 'banks.manage',
  propertiesView: 'properties.view',
  propertiesManage: 'properties.manage',
  assignmentsView: 'assignments.view',
  assignmentsManage: 'assignments.manage',
  inspectionsView: 'inspections.view',
  inspectionsManage: 'inspections.manage',
  valuationView: 'valuation.view',
  valuationManage: 'valuation.manage',
  reportsView: 'reports.view',
  reportsManage: 'reports.manage',
  reportsApprove: 'reports.approve',
  billingView: 'billing.view',
  billingManage: 'billing.manage',
  ratesView: 'rates.view',
  ratesManage: 'rates.manage',
  usersView: 'users.view',
  usersManage: 'users.manage',
  settingsManage: 'settings.manage',
  settingsView: 'settings.view',
  portalUse: 'portal.use',
} as const;
