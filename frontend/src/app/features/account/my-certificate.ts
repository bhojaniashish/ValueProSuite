import { HttpClient } from '@angular/common/http';
import { Component, computed, inject, OnInit, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { environment } from '../../../environments/environment';
import { toProblem } from '../../core/api/problem';
import { ToastService } from '../../core/ui/toast';

interface MyCertificate {
  hasCertificate: boolean; commonName: string | null; issuer: string | null; serialNumber: string | null;
  validFrom: string | null; validTo: string | null; expired: boolean; daysLeft: number | null; nameMatches: boolean; uploadedAt: string | null;
}

/** My digital signature certificate (DSC): a .pfx file and its password, used to digitally sign the final reports I sign. */
@Component({
  selector: 'vp-my-certificate',
  template: `
    <section class="card sec">
      <div class="sec-head">
        <h3><i class="fa-solid fa-certificate"></i> Digital signature certificate (DSC)</h3>
        @if (c(); as x) {
          @if (!x.hasCertificate) { <span class="badge b-gray">Not added</span> }
          @else if (x.expired) { <span class="badge b-danger">Expired</span> }
          @else if (expiringSoon()) { <span class="badge b-warn">Expires in {{ x.daysLeft }} day{{ x.daysLeft === 1 ? '' : 's' }}</span> }
          @else { <span class="badge b-ok">Active</span> }
        }
      </div>
      <div class="sec-body">
        <p class="small muted m0">
          When a report you sign is approved, its PDF is digitally signed with your certificate, so the bank can check in Adobe Reader that it
          came from you and wasn't changed. Without one, reports carry your signature image only.
        </p>

        @if (c()?.hasCertificate) {
          @let x = c()!;
          <dl class="kv">
            <dt>Issued to</dt><dd><b>{{ x.commonName }}</b>
              @if (!x.nameMatches) { <span class="small warn block"><i class="fa-solid fa-triangle-exclamation"></i> Doesn't match your name in ValuPro. Check it's your own certificate.</span> }
            </dd>
            <dt>Issued by</dt><dd>{{ x.issuer }}</dd>
            <dt>Valid</dt><dd [class.warn]="x.expired || expiringSoon()">{{ day(x.validFrom!) }} to {{ day(x.validTo!) }}</dd>
            <dt>Serial no.</dt><dd class="tnum small">{{ x.serialNumber }}</dd>
          </dl>
        }

        @if (replacing() || !c()?.hasCertificate) {
          <form class="up" (submit)="$event.preventDefault(); save()">
            @if (error()) { <div class="alert-inline danger"><i class="fa-solid fa-circle-exclamation"></i> {{ error() }}</div> }
            <div class="fld" [class.invalid]="field() === 'file'">
              <label for="dscfile">Certificate file (.pfx or .p12) <span class="req">*</span></label>
              <input id="dscfile" type="file" accept=".pfx,.p12,application/x-pkcs12" (change)="pick($event)" />
              <span class="hint">Exported with its private key. Up to 100 KB.</span>
            </div>
            <div class="fld" [class.invalid]="field() === 'password'">
              <label for="dscpass">Certificate password</label>
              <input id="dscpass" type="password" autocomplete="off" [value]="password()" (input)="password.set($any($event.target).value)" />
              <span class="hint">Kept encrypted and only used to sign your reports.</span>
            </div>
            <div class="row">
              @if (c()?.hasCertificate) { <button class="btn btn-ghost btn-sm" type="button" (click)="cancel()">Cancel</button> }
              <span class="grow"></span>
              <button class="btn btn-pri" type="submit" [disabled]="!file() || busy()">
                <i class="fa-solid" [class]="busy() ? 'fa-spinner fa-spin' : 'fa-upload'"></i> {{ c()?.hasCertificate ? 'Replace certificate' : 'Add certificate' }}
              </button>
            </div>
          </form>
        } @else {
          <div class="row">
            <button class="btn btn-soft btn-sm" type="button" (click)="replacing.set(true)"><i class="fa-solid fa-arrows-rotate"></i> Replace</button>
            <button class="btn btn-ghost btn-sm danger-text" type="button" (click)="remove()" [disabled]="busy()"><i class="fa-solid fa-trash-can"></i> Remove</button>
          </div>
        }

        <p class="small muted m0 note"><i class="fa-solid fa-circle-info"></i>
          A Class 3 DSC kept on a USB token usually can't be exported as a .pfx. Ask your certifying authority for a document-signing certificate in .pfx form.
        </p>
      </div>
    </section>
  `,
  styles: `
    .sec { padding: 0; }
    .sec-head { display: flex; align-items: center; justify-content: space-between; gap: 10px; padding: 14px 18px; border-bottom: 1px solid var(--line-2); }
    .sec-head h3 { margin: 0; font-size: 15px; display: flex; align-items: center; gap: 8px; }
    .sec-head h3 i { color: var(--brand); }
    .sec-body { display: flex; flex-direction: column; gap: 14px; padding: 16px 18px 18px; }
    .m0 { margin: 0; }
    .kv { display: grid; grid-template-columns: 110px minmax(0, 1fr); gap: 6px 14px; margin: 0; font-size: 14px; }
    .kv dt { color: var(--muted); }
    .kv dd { margin: 0; overflow-wrap: anywhere; }
    .up { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 12px 14px; }
    .up .alert-inline, .up .row { grid-column: 1 / -1; }
    .row { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; }
    .grow { flex: 1; }
    .warn { color: var(--warn); }
    .danger-text { color: var(--danger); }
    .note { display: flex; gap: 8px; align-items: flex-start; }
    .note i { margin-top: 2px; }
    @media (max-width: 599px) { .up { grid-template-columns: minmax(0, 1fr); } .kv { grid-template-columns: minmax(0, 1fr); } }
  `,
})
export class MyCertificateCard implements OnInit {
  private readonly http = inject(HttpClient);
  private readonly toast = inject(ToastService);
  private readonly base = `${environment.apiUrl}/api/account/certificate`;

  protected readonly c = signal<MyCertificate | null>(null);
  protected readonly file = signal<File | null>(null);
  protected readonly password = signal('');
  protected readonly busy = signal(false);
  protected readonly replacing = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly field = signal<string | null>(null);
  protected readonly expiringSoon = computed(() => (this.c()?.daysLeft ?? 999) <= 30);

  async ngOnInit(): Promise<void> {
    try {
      this.c.set(await firstValueFrom(this.http.get<MyCertificate>(this.base)));
    } catch (e) {
      this.error.set(toProblem(e).message);
    }
  }

  protected day(iso: string): string {
    return new Date(iso).toLocaleDateString('en-IN', { day: 'numeric', month: 'short', year: 'numeric' });
  }

  protected pick(e: Event): void {
    this.file.set((e.target as HTMLInputElement).files?.[0] ?? null);
    this.error.set(null);
    this.field.set(null);
  }

  protected cancel(): void {
    this.replacing.set(false);
    this.file.set(null);
    this.password.set('');
    this.error.set(null);
  }

  protected async save(): Promise<void> {
    const f = this.file();
    if (!f || this.busy()) return;
    if (f.size > 100 * 1024) {
      this.field.set('file');
      this.error.set('That file is too large for a certificate (up to 100 KB).');
      return;
    }
    const form = new FormData();
    form.append('file', f, f.name);
    form.append('password', this.password());
    this.busy.set(true);
    this.error.set(null);
    this.field.set(null);
    try {
      this.c.set(await firstValueFrom(this.http.put<MyCertificate>(this.base, form)));
      this.cancel();
      this.toast.ok('Certificate saved', 'Reports you sign will be digitally signed with it.');
    } catch (e) {
      const p = toProblem(e);
      this.field.set(Object.keys(p.fields)[0] ?? null);
      this.error.set(Object.values(p.fields)[0] ?? p.message);
    } finally {
      this.password.set('');
      this.busy.set(false);
    }
  }

  protected async remove(): Promise<void> {
    if (!confirm('Remove your certificate? Reports you sign afterwards carry the signature image only.')) return;
    this.busy.set(true);
    try {
      this.c.set(await firstValueFrom(this.http.delete<MyCertificate>(this.base)));
      this.toast.ok('Certificate removed');
    } catch (e) {
      this.toast.error('Could not remove', toProblem(e).message);
    } finally {
      this.busy.set(false);
    }
  }
}
