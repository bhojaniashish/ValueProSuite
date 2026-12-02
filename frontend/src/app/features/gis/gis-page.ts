import { AfterViewInit, Component, computed, ElementRef, inject, OnDestroy, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import type * as Leaflet from 'leaflet';
import type {} from 'leaflet.markercluster';
import { firstValueFrom } from 'rxjs';
import { toProblem } from '../../core/api/problem';
import { ToastService } from '../../core/ui/toast';
import { caseTypeLabel, statusMeta } from '../assignments/assignments.api';
import { PROPERTY_TYPES, propertyType, PropertyType } from '../properties/properties.api';
import { short } from '../valuations/valuations.api';
import {
  Comparable, distance, GisApi, MapData, MapProperty, MapShow, NearbyResult, OVERDUE_COLOR, PIN_META, PinState, SiteFix,
} from './gis.api';

type L = typeof Leaflet;

/**
 * Leaflet is loaded only when the map opens. The cluster plugin is an old-style script that adds itself to a global `L`,
 * so it needs Leaflet's CommonJS exports object (or a mutable copy of an ES module namespace) on `window.L`.
 */
async function loadLeaflet(): Promise<L> {
  const mod = (await import('leaflet')) as L & { default?: L };
  const L = mod.default ?? ({ ...mod } as L);
  (window as unknown as { L: L }).L = L;
  await import('leaflet.markercluster');
  return L;
}

/** OpenStreetMap's own tiles: fine for an office's use; a busy SaaS should move to a tile provider (one line here). */
const TILES = 'https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png';
const ATTRIBUTION = '&copy; <a href="https://www.openstreetmap.org/copyright" target="_blank" rel="noopener">OpenStreetMap</a> contributors';
const INDIA: [number, number] = [22.5, 78.9];

interface Placing { id: string; code: string; move: boolean }

@Component({
  selector: 'vp-gis-page',
  imports: [FormsModule, RouterLink],
  templateUrl: './gis-page.html',
  styleUrl: './gis-page.scss',
})
export class GisPage implements AfterViewInit, OnDestroy {
  private readonly api = inject(GisApi);
  private readonly toast = inject(ToastService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly mapEl = viewChild.required<ElementRef<HTMLDivElement>>('mapEl');

  protected readonly types = PROPERTY_TYPES;
  protected readonly pins = (['open', 'done', 'none'] as PinState[]).map((s) => ({ state: s, ...PIN_META[s] }));
  protected readonly overdueColor = OVERDUE_COLOR;
  protected readonly statusMeta = statusMeta;
  protected readonly caseTypeLabel = caseTypeLabel;
  protected readonly propertyType = propertyType;
  protected readonly short = short;
  protected readonly distance = distance;
  protected readonly radii = [1, 2, 5];
  protected readonly pinColor = (s: PinState) => PIN_META[s].color;

  // filters
  protected readonly show = signal<MapShow>('All');
  protected bankId: string | null = null;
  protected valuerId: string | null = null;
  protected type: PropertyType | null = null;
  protected search = '';
  protected readonly showFixes = signal(true);

  protected readonly data = signal<MapData | null>(null);
  protected readonly loading = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly mapError = signal<string | null>(null);

  protected readonly selectedId = signal<string | null>(null);
  protected readonly selected = computed(() => this.data()?.properties.find((p) => p.id === this.selectedId()) ?? null);
  protected readonly selectedFixes = computed(() => this.data()?.siteFixes.filter((f) => f.propertyId === this.selectedId()) ?? []);
  protected readonly radius = signal(2);
  protected readonly nearby = signal<NearbyResult | null>(null);
  protected readonly nearbyLoading = signal(false);
  protected readonly sameType = signal(false);

  protected readonly placing = signal<Placing | null>(null);
  protected readonly dropped = signal<{ lat: number; lng: number } | null>(null);
  protected readonly saving = signal(false);
  protected readonly locating = signal(false);

  protected readonly counts = computed(() => {
    const c = { open: 0, done: 0, none: 0, overdue: 0, far: 0 };
    for (const p of this.data()?.properties ?? []) {
      c[p.state]++;
      if (p.latest?.overdue) c.overdue++;
    }
    c.far = this.data()?.siteFixes.filter((f) => f.far).length ?? 0;
    return c;
  });

  private L?: L;
  private map?: Leaflet.Map;
  private cluster?: Leaflet.MarkerClusterGroup;
  private fixLayer?: Leaflet.LayerGroup;
  private nearLayer?: Leaflet.LayerGroup;
  private meLayer?: Leaflet.LayerGroup;
  private dropMarker?: Leaflet.Marker;
  private readonly markers = new Map<string, Leaflet.Marker>();
  private fitted = false;
  private focusId: string | null = this.route.snapshot.queryParamMap.get('property');
  private searchTimer?: ReturnType<typeof setTimeout>;

  async ngAfterViewInit(): Promise<void> {
    void this.load();
    try {
      this.L = await loadLeaflet();
    } catch {
      this.mapError.set('The map could not be loaded. Check the internet connection and reload.');
      return;
    }
    const L = this.L;
    this.map = L.map(this.mapEl().nativeElement, { center: INDIA, zoom: 5, zoomControl: false, worldCopyJump: true });
    L.control.zoom({ position: 'topright' }).addTo(this.map);
    L.tileLayer(TILES, { maxZoom: 19, attribution: ATTRIBUTION }).addTo(this.map);
    this.cluster = L.markerClusterGroup({
      showCoverageOnHover: false,
      maxClusterRadius: 45,
      spiderfyOnMaxZoom: true,
      iconCreateFunction: (c) =>
        L.divIcon({ html: `<span class="vp-cluster"><b>${c.getChildCount()}</b></span>`, className: 'vp-cluster-wrap', iconSize: [40, 40] }),
    }).addTo(this.map);
    this.fixLayer = L.layerGroup().addTo(this.map);
    this.nearLayer = L.layerGroup().addTo(this.map);
    this.meLayer = L.layerGroup().addTo(this.map);
    this.map.on('click', (e: Leaflet.LeafletMouseEvent) => this.mapClicked(e.latlng));
    this.render();
  }

  ngOnDestroy(): void {
    clearTimeout(this.searchTimer);
    this.map?.remove();
  }

  // ---------- data ----------

  protected async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      const d = await firstValueFrom(
        this.api.map({ show: this.show(), bankId: this.bankId, valuerId: this.valuerId, type: this.type, search: this.search }),
      );
      this.data.set(d);
      if (this.selectedId() && !d.properties.some((p) => p.id === this.selectedId())) this.clearSelection();
      this.render();
    } catch (e) {
      this.error.set(toProblem(e).message);
    } finally {
      this.loading.set(false);
    }
  }

  protected setShow(s: MapShow): void {
    this.show.set(s);
    void this.load();
  }

  protected searchChanged(): void {
    clearTimeout(this.searchTimer);
    this.searchTimer = setTimeout(() => void this.load(), 300);
  }

  protected toggleFixes(): void {
    this.showFixes.update((v) => !v);
    this.renderFixes();
  }

  // ---------- drawing ----------

  private render(): void {
    const L = this.L;
    const d = this.data();
    if (!L || !this.map || !this.cluster || !d) return;

    this.cluster.clearLayers();
    this.markers.clear();
    const list: Leaflet.Marker[] = [];
    for (const p of d.properties) {
      const m = L.marker([p.latitude, p.longitude], { icon: this.pinIcon(p, p.id === this.selectedId()), keyboard: true, title: p.code });
      m.bindTooltip(`<b>${esc(p.code)}</b> · ${esc(propertyType(p.type).label)}${p.latest ? `<br>${esc(p.latest.number)}` : ''}`, {
        direction: 'top', offset: [0, -30],
      });
      m.on('click', () => this.select(p.id, false));
      this.markers.set(p.id, m);
      list.push(m);
    }
    this.cluster.addLayers(list);
    this.renderFixes();

    if (this.focusId) {
      const id = this.focusId;
      this.focusId = null;
      this.fitted = true;
      if (d.properties.some((p) => p.id === id)) this.select(id, true);
      else if (d.unmapped.some((u) => u.id === id)) {
        this.fitAll();
        const u = d.unmapped.find((x) => x.id === id)!;
        if (d.canPlace) this.startPlacing(u.id, u.code, false);
      }
    } else if (!this.fitted) {
      this.fitted = true;
      this.fitAll();
    }
  }

  private renderFixes(): void {
    const L = this.L;
    const d = this.data();
    if (!L || !this.fixLayer || !d) return;
    this.fixLayer.clearLayers();
    if (!this.showFixes()) return;
    const props = new Map(d.properties.map((p) => [p.id, p]));
    for (const f of d.siteFixes) {
      const p = props.get(f.propertyId);
      if (!p) continue;
      const color = f.far ? OVERDUE_COLOR : '#0d9488';
      L.polyline([[f.latitude, f.longitude], [p.latitude, p.longitude]], { color, weight: 2, dashArray: '6 6', opacity: 0.8, interactive: false })
        .addTo(this.fixLayer);
      L.circleMarker([f.latitude, f.longitude], { radius: 7, color: '#fff', weight: 2, fillColor: color, fillOpacity: 1 })
        .bindTooltip(this.fixText(f), { direction: 'top' })
        .on('click', () => this.select(p.id, false))
        .addTo(this.fixLayer);
    }
  }

  private fixText(f: SiteFix): string {
    const far = f.distanceMetres != null ? `${distance(f.distanceMetres)} from the property` : 'Distance unknown';
    return `<b>${esc(f.number)}</b> · location captured at site<br>${far}${f.far ? ' — check' : ''}`;
  }

  private pinIcon(p: MapProperty, selected: boolean): Leaflet.DivIcon {
    const color = PIN_META[p.state].color;
    const cls = ['vp-pin', selected ? 'sel' : '', p.latest?.overdue ? 'late' : ''].join(' ');
    return this.L!.divIcon({
      html: `<span class="${cls}" style="--c:${color}"><i class="fa-solid ${propertyType(p.type).icon}"></i></span>`,
      className: 'vp-pin-wrap',
      iconSize: [30, 30],
      iconAnchor: [15, 36],
      tooltipAnchor: [0, 0],
    });
  }

  private fitAll(): void {
    const d = this.data();
    if (!this.map || !this.L || !d) return;
    if (!d.properties.length) {
      this.map.setView(INDIA, 5);
      return;
    }
    const b = this.L.latLngBounds(d.properties.map((p) => [p.latitude, p.longitude] as [number, number]));
    this.map.fitBounds(b, { padding: [40, 40], maxZoom: 15 });
  }

  protected zoomToAll(): void {
    this.fitAll();
  }

  // ---------- selection & nearby ----------

  protected select(id: string, fly: boolean): void {
    const before = this.selectedId();
    this.selectedId.set(id);
    for (const pid of [before, id]) {
      const p = pid && this.data()?.properties.find((x) => x.id === pid);
      if (p) this.markers.get(p.id)?.setIcon(this.pinIcon(p, p.id === id));
    }
    const m = this.markers.get(id);
    if (fly && m && this.cluster && this.map) {
      const map = this.map;
      this.cluster.zoomToShowLayer(m, () => map.setView(m.getLatLng(), Math.max(map.getZoom(), 16)));
    }
    void this.loadNearby();
  }

  protected clearSelection(): void {
    const before = this.selected();
    this.selectedId.set(null);
    this.nearby.set(null);
    this.nearLayer?.clearLayers();
    if (before) this.markers.get(before.id)?.setIcon(this.pinIcon(before, false));
  }

  protected setRadius(km: number): void {
    this.radius.set(km);
    void this.loadNearby();
  }

  protected toggleSameType(): void {
    this.sameType.update((v) => !v);
    void this.loadNearby();
  }

  private async loadNearby(): Promise<void> {
    const p = this.selected();
    this.nearLayer?.clearLayers();
    if (!p || !this.data()?.showsValues) {
      this.nearby.set(null);
      return;
    }
    if (this.L && this.nearLayer) {
      this.L.circle([p.latitude, p.longitude], {
        radius: this.radius() * 1000, color: '#c8104f', weight: 1.5, dashArray: '4 6', fillOpacity: 0.04, interactive: false,
      }).addTo(this.nearLayer);
    }
    this.nearbyLoading.set(true);
    try {
      const r = await firstValueFrom(this.api.nearby(p.latitude, p.longitude, this.radius(), p.id, this.sameType() ? p.type : null));
      if (this.selectedId() === p.id) this.nearby.set(r);
    } catch {
      this.nearby.set(null);
    } finally {
      this.nearbyLoading.set(false);
    }
  }

  protected openComparable(c: Comparable): void {
    if (this.data()?.properties.some((p) => p.id === c.propertyId)) this.select(c.propertyId, true);
    else void this.router.navigate(['/assignments', c.assignmentId]);
  }

  protected directions(p: MapProperty): string {
    return `https://www.google.com/maps/dir/?api=1&destination=${p.latitude},${p.longitude}`;
  }

  protected rate(v: number | null): string {
    return v == null ? '—' : `₹${Math.round(v).toLocaleString('en-IN')}`;
  }

  protected date(iso: string | null): string {
    return iso ? new Date(iso).toLocaleDateString('en-IN', { day: 'numeric', month: 'short', year: 'numeric' }) : '—';
  }

  protected dueText(d: string): string {
    return new Date(d + 'T00:00:00').toLocaleDateString('en-IN', { day: 'numeric', month: 'short' });
  }

  // ---------- placing a pin ----------

  protected startPlacing(id: string, code: string, move: boolean): void {
    this.placing.set({ id, code, move });
    this.dropped.set(null);
    this.dropMarker?.remove();
    this.dropMarker = undefined;
    const p = move ? this.data()?.properties.find((x) => x.id === id) : null;
    if (p) this.putDropMarker(p.latitude, p.longitude);
  }

  protected cancelPlacing(): void {
    this.placing.set(null);
    this.dropped.set(null);
    this.dropMarker?.remove();
    this.dropMarker = undefined;
  }

  private mapClicked(at: Leaflet.LatLng): void {
    if (this.placing()) this.putDropMarker(at.lat, at.lng);
  }

  private putDropMarker(lat: number, lng: number): void {
    const L = this.L;
    if (!L || !this.map) return;
    this.dropped.set({ lat, lng });
    if (this.dropMarker) {
      this.dropMarker.setLatLng([lat, lng]);
      return;
    }
    this.dropMarker = L.marker([lat, lng], {
      draggable: true, autoPan: true, zIndexOffset: 1000,
      icon: L.divIcon({ html: '<span class="vp-pin drop" style="--c:#c8104f"><i class="fa-solid fa-location-dot"></i></span>', className: 'vp-pin-wrap', iconSize: [30, 30], iconAnchor: [15, 36] }),
    }).addTo(this.map);
    this.dropMarker.on('dragend', () => {
      const ll = this.dropMarker!.getLatLng();
      this.dropped.set({ lat: ll.lat, lng: ll.lng });
    });
  }

  protected async savePlace(): Promise<void> {
    const pl = this.placing();
    const at = this.dropped();
    if (!pl || !at) return;
    this.saving.set(true);
    try {
      const saved = await firstValueFrom(this.api.setLocation(pl.id, round(at.lat), round(at.lng)));
      this.toast.ok(pl.move ? 'Pin moved' : 'Placed on the map', `${saved.code} saved at ${saved.latitude.toFixed(5)}, ${saved.longitude.toFixed(5)}`);
      this.cancelPlacing();
      this.focusId = saved.id;
      await this.load();
    } catch (e) {
      this.toast.error('Could not save the location', toProblem(e).message);
    } finally {
      this.saving.set(false);
    }
  }

  // ---------- my location ----------

  protected locateMe(): void {
    if (!navigator.geolocation) {
      this.toast.error('Location not available', 'This browser cannot share its location.');
      return;
    }
    this.locating.set(true);
    navigator.geolocation.getCurrentPosition(
      (pos) => {
        this.locating.set(false);
        const L = this.L;
        if (!L || !this.map || !this.meLayer) return;
        const { latitude: lat, longitude: lng, accuracy } = pos.coords;
        this.meLayer.clearLayers();
        L.circle([lat, lng], { radius: accuracy, color: '#2563eb', weight: 1, fillOpacity: 0.08, interactive: false }).addTo(this.meLayer);
        L.circleMarker([lat, lng], { radius: 7, color: '#fff', weight: 3, fillColor: '#2563eb', fillOpacity: 1 })
          .bindTooltip('You are here', { direction: 'top' }).addTo(this.meLayer);
        this.map.setView([lat, lng], Math.max(this.map.getZoom(), 15));
        if (this.placing()) this.putDropMarker(lat, lng);
      },
      (err) => {
        this.locating.set(false);
        this.toast.error('Could not find you', err.code === err.PERMISSION_DENIED ? 'Allow location access for this site and try again.' : 'Try again in the open.');
      },
      { enableHighAccuracy: true, timeout: 15_000, maximumAge: 30_000 },
    );
  }
}

function round(v: number): number {
  return Math.round(v * 1e6) / 1e6;
}

function esc(s: string): string {
  return s.replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]!);
}
