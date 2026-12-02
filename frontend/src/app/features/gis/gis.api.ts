import { HttpClient, HttpParams } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import type { AssignmentStatus, CaseType } from '../assignments/assignments.api';
import type { PropertyType } from '../properties/properties.api';

export type MapShow = 'All' | 'Open' | 'Done' | 'NoCase';
export type PinState = 'open' | 'done' | 'none';

export interface MapCase {
  id: string; number: string; status: AssignmentStatus; caseType: CaseType; bankShortCode: string; bankColor: string;
  valuerName: string; dueDate: string; overdue: boolean; fairMarketValue: number | null; valuedAt: string | null;
}

export interface MapProperty {
  id: string; code: string; type: PropertyType; ownerName: string; address: string; city: string | null;
  latitude: number; longitude: number; landArea: number | null; builtUpArea: number | null;
  state: PinState; caseCount: number; latest: MapCase | null;
}

export interface SiteFix {
  assignmentId: string; number: string; propertyId: string; latitude: number; longitude: number;
  accuracyMetres: number | null; distanceMetres: number | null; far: boolean; at: string | null;
}

export interface UnmappedProperty { id: string; code: string; type: PropertyType; ownerName: string; address: string; city: string | null }
export interface MapOption { id: string; name: string; code: string | null; color: string | null }

export interface MapData {
  properties: MapProperty[]; siteFixes: SiteFix[]; unmapped: UnmappedProperty[]; unmappedTotal: number;
  banks: MapOption[]; valuers: MapOption[]; showsValues: boolean; canPlace: boolean;
}

export interface MapQuery { bankId: string | null; valuerId: string | null; show: MapShow; type: PropertyType | null; search: string }

export interface Comparable {
  propertyId: string; code: string; type: PropertyType; address: string; distanceMetres: number; assignmentId: string; number: string;
  valuedAt: string; fairMarketValue: number; areaSqFt: number | null; areaBasis: 'built-up' | 'land' | null; ratePerSqFt: number | null;
}
export interface NearbyResult { radiusKm: number; items: Comparable[]; medianRatePerSqFt: number | null }

/** Pin colour and label per state of the latest case. */
export const PIN_META: Record<PinState, { label: string; color: string }> = {
  open: { label: 'Case in progress', color: '#2563eb' },
  done: { label: 'Report submitted', color: '#16a34a' },
  none: { label: 'No case yet', color: '#8a94a6' },
};
export const OVERDUE_COLOR = '#dc2626';

/** "94.4 km" / "350 m". */
export function distance(m: number): string {
  return m >= 1000 ? `${(m / 1000).toFixed(m >= 10_000 ? 0 : 1)} km` : `${Math.round(m)} m`;
}

@Injectable({ providedIn: 'root' })
export class GisApi {
  private readonly http = inject(HttpClient);
  private readonly base = `${environment.apiUrl}/api/gis`;

  map(q: MapQuery): Observable<MapData> {
    let p = new HttpParams().set('show', q.show);
    if (q.bankId) p = p.set('bankId', q.bankId);
    if (q.valuerId) p = p.set('valuerId', q.valuerId);
    if (q.type) p = p.set('type', q.type);
    if (q.search.trim()) p = p.set('search', q.search.trim());
    return this.http.get<MapData>(`${this.base}/map`, { params: p });
  }

  nearby(lat: number, lng: number, radiusKm: number, excludePropertyId: string | null, type: PropertyType | null): Observable<NearbyResult> {
    let p = new HttpParams().set('latitude', lat).set('longitude', lng).set('radiusKm', radiusKm);
    if (excludePropertyId) p = p.set('excludePropertyId', excludePropertyId);
    if (type) p = p.set('type', type);
    return this.http.get<NearbyResult>(`${this.base}/nearby`, { params: p });
  }

  setLocation(propertyId: string, latitude: number, longitude: number): Observable<MapProperty> {
    return this.http.put<MapProperty>(`${this.base}/properties/${propertyId}/location`, { latitude, longitude });
  }
}
