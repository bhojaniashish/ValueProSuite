import { Component, inject, input, OnInit, output, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { toProblem } from '../../core/api/problem';
import { Dialog } from '../../core/ui/dialog';
import { CASE_TYPES, CaseType, PURPOSES } from '../assignments/assignments.api';
import { today } from '../billing/billing.api';
import { PROPERTY_TYPES, PropertyType } from '../properties/properties.api';
import { BankRequestItem, PortalApi, PortalBranch } from './portal.api';

/** Bank staff ask the firm for a valuation. The office accepts it into a case or declines it. */
@Component({
  selector: 'vp-portal-request-dialog',
  imports: [Dialog, ReactiveFormsModule],
  template: `
    <vp-dialog title="Request a valuation" subtitle="The valuer's office confirms it and assigns a valuer" icon="fa-paper-plane" (closed)="closed.emit()">
      <form id="reqForm" class="form-grid" [formGroup]="form" (ngSubmit)="save()" novalidate>
        @if (error()) { <div class="alert-inline danger col-2"><i class="fa-solid fa-circle-exclamation"></i> {{ error() }}</div> }

        @if (branches().length > 1) {
          <div class="fld col-2">
            <label for="rbranch">Branch</label>
            <select id="rbranch" formControlName="branchId">
              <option value="">Not branch-specific</option>
              @for (b of branches(); track b.id) { <option [value]="b.id">{{ b.name }}{{ b.city ? ' · ' + b.city : '' }}</option> }
            </select>
          </div>
        }
        <div class="fld">
          <label for="rtype">Case type</label>
          <select id="rtype" formControlName="caseType">
            @for (c of caseTypes; track c.value) { <option [value]="c.value">{{ c.label }}</option> }
          </select>
        </div>
        <div class="fld">
          <label for="rpurpose">Purpose</label>
          <input id="rpurpose" formControlName="purpose" list="rpurposes" placeholder="Home loan" />
          <datalist id="rpurposes">@for (p of purposes; track p) { <option [value]="p"></option> }</datalist>
        </div>
        <div class="fld"><label for="rref">Loan / reference no.</label><input id="rref" formControlName="bankReference" /></div>
        <div class="fld" [class.invalid]="bad('neededBy')">
          <label for="rneed">Report needed by</label>
          <input id="rneed" type="date" formControlName="neededBy" [min]="today" />
          @if (server()['neededBy']) { <span class="err">{{ server()['neededBy'] }}</span> }
        </div>

        <div class="fld" [class.invalid]="bad('applicantName')">
          <label for="rapp">Applicant <span class="req">*</span></label>
          <input id="rapp" formControlName="applicantName" autocomplete="off" />
          @if (bad('applicantName')) { <span class="err">{{ server()['applicantName'] ?? "Enter the applicant's name." }}</span> }
        </div>
        <div class="fld" [class.invalid]="bad('applicantPhone')">
          <label for="rphone">Applicant phone</label>
          <input id="rphone" type="tel" formControlName="applicantPhone" />
          @if (server()['applicantPhone']) { <span class="err">{{ server()['applicantPhone'] }}</span> }
        </div>

        <div class="fld">
          <label for="rptype">Property type</label>
          <select id="rptype" formControlName="propertyType">
            <option value="">Not sure</option>
            @for (t of propertyTypes; track t.value) { <option [value]="t.value">{{ t.label }}</option> }
          </select>
        </div>
        <div class="fld"><label for="rcity">City</label><input id="rcity" formControlName="city" /></div>
        <div class="fld col-2" [class.invalid]="bad('propertyAddress')">
          <label for="raddr">Property address <span class="req">*</span></label>
          <textarea id="raddr" rows="2" formControlName="propertyAddress"></textarea>
          @if (bad('propertyAddress')) { <span class="err">{{ server()['propertyAddress'] ?? 'Enter the property address.' }}</span> }
        </div>
        <div class="fld" [class.invalid]="bad('pincode')">
          <label for="rpin">Pincode</label>
          <input id="rpin" inputmode="numeric" maxlength="6" formControlName="pincode" />
          @if (bad('pincode')) { <span class="err">{{ server()['pincode'] ?? 'A pincode has 6 digits.' }}</span> }
        </div>
        <div class="fld"></div>
        <div class="fld"><label for="rcname">Site contact</label><input id="rcname" formControlName="contactName" placeholder="Who will show the property" /></div>
        <div class="fld" [class.invalid]="!!server()['contactPhone']">
          <label for="rcphone">Contact phone</label>
          <input id="rcphone" type="tel" formControlName="contactPhone" />
          @if (server()['contactPhone']) { <span class="err">{{ server()['contactPhone'] }}</span> }
        </div>
        <div class="fld col-2"><label for="rrem">Notes for the valuer</label><textarea id="rrem" rows="2" formControlName="remarks"></textarea></div>
      </form>
      <ng-container footer>
        <button class="btn btn-ghost" type="button" (click)="closed.emit()">Cancel</button>
        <button class="btn btn-pri" type="submit" form="reqForm" [disabled]="busy()">
          <i class="fa-solid" [class]="busy() ? 'fa-spinner fa-spin' : 'fa-paper-plane'"></i> Send request
        </button>
      </ng-container>
    </vp-dialog>
  `,
  styles: `.err { font-size: 12px; color: var(--danger); }`,
})
export class PortalRequestDialog implements OnInit {
  private readonly api = inject(PortalApi);
  /** Branches the user may raise for (whole-bank users get all of them; branch users none to pick). */
  readonly branches = input<PortalBranch[]>([]);
  readonly saved = output<BankRequestItem>();
  readonly closed = output<void>();

  protected readonly caseTypes = CASE_TYPES;
  protected readonly purposes = PURPOSES;
  protected readonly propertyTypes = PROPERTY_TYPES;
  protected readonly today = today();
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly server = signal<Record<string, string>>({});

  protected readonly form = inject(NonNullableFormBuilder).group({
    branchId: [''],
    caseType: ['Valuation' as CaseType],
    purpose: ['Home loan', Validators.maxLength(100)],
    bankReference: ['', Validators.maxLength(60)],
    neededBy: [''],
    applicantName: ['', [Validators.required, Validators.maxLength(150)]],
    applicantPhone: ['', Validators.maxLength(20)],
    propertyType: ['' as PropertyType | ''],
    city: ['', Validators.maxLength(80)],
    propertyAddress: ['', [Validators.required, Validators.maxLength(500)]],
    pincode: ['', Validators.pattern(/^\d{6}$/)],
    contactName: ['', Validators.maxLength(150)],
    contactPhone: ['', Validators.maxLength(20)],
    remarks: ['', Validators.maxLength(1000)],
  });

  ngOnInit(): void {
    this.form.valueChanges.subscribe(() => this.server.set({}));
  }

  protected bad(name: string): boolean {
    if (this.server()[name]) return true;
    const c = this.form.get(name);
    return !!c && c.touched && c.invalid;
  }

  protected async save(): Promise<void> {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    const v = this.form.getRawValue();
    const blank = (s: string) => s.trim() || null;
    this.busy.set(true);
    this.error.set(null);
    try {
      this.saved.emit(
        await firstValueFrom(
          this.api.raise({
            branchId: v.branchId || null, caseType: v.caseType, purpose: blank(v.purpose), bankReference: blank(v.bankReference),
            applicantName: v.applicantName.trim(), applicantPhone: blank(v.applicantPhone), propertyType: v.propertyType || null,
            propertyAddress: v.propertyAddress.trim(), city: blank(v.city), pincode: blank(v.pincode), neededBy: v.neededBy || null,
            contactName: blank(v.contactName), contactPhone: blank(v.contactPhone), remarks: blank(v.remarks),
          }),
        ),
      );
    } catch (e) {
      const p = toProblem(e);
      this.server.set(p.fields);
      if (!Object.keys(p.fields).length) this.error.set(p.message);
    } finally {
      this.busy.set(false);
    }
  }
}
