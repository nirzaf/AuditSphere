import {
  afterNextRender,
  Component,
  DestroyRef,
  ElementRef,
  effect,
  HostListener,
  inject,
  Injector,
  signal,
  untracked,
  viewChild,
  viewChildren,
} from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatDialog, MatDialogRef } from '@angular/material/dialog';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { firstValueFrom, Subscription, timeout } from 'rxjs';
import { SessionService } from '../../core/session';
import { Drafts } from '../../core/drafts';
import { exactDecimal, guidPattern } from '../../core/contracts';
import { PageHeader, StatusChip, UtcTimePipe } from '../../core/ui';
import { UnsavedChangesDialog } from '../../core/unsaved-changes';
interface Opportunity {
  id: string;
  serviceRoute: string;
  entityScope: string;
  stage: string;
  expectedFee: string | null;
  currency: string | null;
  periodStart: string;
  periodEnd: string;
  createdAt: string;
  proposalId: string | null;
  revision: string;
  acceptanceClientId: string | null;
  acceptanceProcess: 'CLIENT_ACCEPTANCE' | 'CONTINUANCE';
  acceptanceStatus: string;
  canPrepareCommercial: boolean;
}
type LeadActivityAction =
  | 'LEAD_CREATED'
  | 'LEAD_QUALIFIED'
  | 'OPPORTUNITY_CREATED'
  | 'PROPOSAL_REVISION_CREATED'
  | 'PROPOSAL_REVIEWED'
  | 'PROPOSAL_MARKED_SENT'
  | 'PROPOSAL_ACCEPTED'
  | 'PROPOSAL_DECLINED'
  | 'CLIENT_CONVERSION_LINKED';
interface LeadActivity {
  id: string;
  action: LeadActivityAction;
  occurredAt: string;
  actorName: string;
  actorUserId: string | null;
  isBackfill: boolean;
  fromState: string | null;
  toState: string | null;
  sourceChannel: string | null;
  ownerName: string | null;
  ownerUserId: string | null;
  serviceRoute: string | null;
  opportunityId: string | null;
  proposalId: string | null;
  proposalRevision: string | null;
  clientId: string | null;
}
interface LeadWorkspace {
  id: string;
  name: string;
  status: string;
  source: string;
  ownerUserId: string | null;
  ownerName: string;
  createdAt: string;
  opportunities: Opportunity[];
  opportunitiesHasMore: boolean;
  history: LeadActivity[];
  historyHasMore: boolean;
  hasLegacyHistoryGap: boolean;
  serviceRoutes: { id: string; serviceRoute: string; heading: string; entityScopeTemplate: string }[];
  unlistedServiceRequests: UnlistedServiceRouteRequest[];
  canReviewUnlistedServices: boolean;
}
interface UnlistedServiceRouteRequest {
  id: string;
  requestId: string;
  requestedServiceName: string;
  serviceSummary: string;
  prospectiveLegalName: string;
  prospectiveRegistrationNumber: string | null;
  prospectiveJurisdiction: string | null;
  entityScope: string;
  periodStart: string;
  periodEnd: string;
  status: 'SUBMITTED' | 'APPROVED_PENDING_PROFILE' | 'REJECTED';
  submittedByUserId: string;
  submittedBy: string;
  submittedAt: string;
  reviewRationale: string | null;
  decisionRequestId: string | null;
  decidedBy: string | null;
  decidedAt: string | null;
}
type HistoryFocusOrigin = { element: Element; interaction: number };
type OpportunityFocusOrigin = { element: HTMLButtonElement; interaction: number; owner: string };
interface OpportunityCreateIntent {
  leadId: string;
  requestId: string;
  serviceRoute: string;
  prospectiveLegalName: string;
  prospectiveRegistrationNumber: string | null;
  prospectiveJurisdiction: string | null;
  entityScope: string;
  entityScopeConfirmed: boolean;
  entityScopeManuallyEdited: boolean;
  periodStart: string;
  periodEnd: string;
  submissionPending: true;
}
interface ProposalCreateIntent {
  leadId: string;
  opportunityId: string;
  requestId: string;
  expectedRevision: string;
  serviceProfile: string;
  scope: string;
  exclusions: string;
  deliverables: string;
  dependencies: string;
  timeline: string;
  fee: string;
  currency: string;
  periodStart: string;
  periodEnd: string;
  submissionPending: true;
}
interface UnlistedServiceCreateIntent {
  leadId: string;
  requestId: string;
  actorUserId: string;
  requestedServiceName: string;
  serviceSummary: string;
  prospectiveLegalName: string;
  prospectiveRegistrationNumber: string | null;
  prospectiveJurisdiction: string | null;
  entityScope: string;
  entityScopeConfirmed: boolean;
  periodStart: string;
  periodEnd: string;
  submissionPending: true;
}
interface UnlistedServiceReviewIntent {
  requestId: string;
  actorUserId: string;
  serviceRouteRequestId: string;
  decision: 'APPROVE_FOR_PROFILE' | 'REJECT';
  rationale: string;
  submissionPending: true;
}
export function decodeOpportunities(value: unknown): LeadWorkspace {
  if (!value || typeof value !== 'object') throw new Error('Unsupported lead');
  const v = value as Record<string, unknown>;
  if (
    typeof v['id'] !== 'string' ||
    !guidPattern.test(v['id']) ||
    typeof v['name'] !== 'string' ||
    typeof v['status'] !== 'string' ||
    typeof v['source'] !== 'string' ||
    (v['ownerUserId'] !== null && (typeof v['ownerUserId'] !== 'string' || !guidPattern.test(v['ownerUserId']))) ||
    typeof v['ownerName'] !== 'string' ||
    typeof v['createdAt'] !== 'string' ||
    !Number.isFinite(Date.parse(v['createdAt'])) ||
    !Array.isArray(v['opportunities']) ||
    v['opportunities'].length > 100 ||
    typeof v['opportunitiesHasMore'] !== 'boolean' ||
    (v['opportunitiesHasMore'] && v['opportunities'].length === 0) ||
    !Array.isArray(v['history']) ||
    v['history'].length > 200 ||
    typeof v['historyHasMore'] !== 'boolean' ||
    typeof v['hasLegacyHistoryGap'] !== 'boolean'
  )
    throw new Error('Unsupported lead');
  for (const o of v['opportunities']) {
    if (
      !o ||
      typeof o['id'] !== 'string' ||
      !guidPattern.test(o['id']) ||
      !['serviceRoute', 'entityScope', 'stage', 'periodStart', 'periodEnd', 'acceptanceProcess', 'acceptanceStatus'].every(
        (k) => typeof o[k] === 'string',
      ) ||
      typeof o['createdAt'] !== 'string' ||
      !Number.isFinite(Date.parse(o['createdAt'])) ||
      (o['expectedFee'] !== null && !exactDecimal(o['expectedFee'])) ||
      (o['currency'] !== null && (typeof o['currency'] !== 'string' || !/^[A-Z]{3}$/.test(o['currency']))) ||
      (o['expectedFee'] === null) !== (o['currency'] === null) ||
      !['CLIENT_ACCEPTANCE', 'CONTINUANCE'].includes(o['acceptanceProcess']) ||
      typeof o['canPrepareCommercial'] !== 'boolean' ||
      (o['acceptanceClientId'] !== null && (typeof o['acceptanceClientId'] !== 'string' || !guidPattern.test(o['acceptanceClientId']))) ||
      typeof o['revision'] !== 'string' ||
      !/^\d{1,19}$/.test(o['revision']) ||
      (o['proposalId'] !== null &&
        (typeof o['proposalId'] !== 'string' || !guidPattern.test(o['proposalId'])))
    )
      throw new Error('Unsupported opportunity');
  }
  if (!Array.isArray(v['serviceRoutes']) || v['serviceRoutes'].length > 20 ||
      (v['serviceRoutes'] as Record<string, unknown>[]).some((r) => !r ||
        typeof r['id'] !== 'string' || typeof r['serviceRoute'] !== 'string' || typeof r['heading'] !== 'string' ||
        typeof r['entityScopeTemplate'] !== 'string' || !r['entityScopeTemplate'].includes('{clientName}')))
    throw new Error('Unsupported service routes');
  const unlistedRequests = v['unlistedServiceRequests'] === undefined ? [] : v['unlistedServiceRequests'];
  if (!Array.isArray(unlistedRequests) || unlistedRequests.length > 100 ||
      (v['canReviewUnlistedServices'] !== undefined && typeof v['canReviewUnlistedServices'] !== 'boolean'))
    throw new Error('Unsupported unlisted service requests');
  for (const item of unlistedRequests as Record<string, unknown>[]) {
    if (!item || typeof item['id'] !== 'string' || !guidPattern.test(item['id']) ||
        typeof item['requestId'] !== 'string' || !guidPattern.test(item['requestId']) ||
        !['requestedServiceName', 'serviceSummary', 'prospectiveLegalName', 'entityScope', 'periodStart', 'periodEnd', 'submittedBy']
          .every((key) => typeof item[key] === 'string') ||
        !['prospectiveRegistrationNumber', 'prospectiveJurisdiction', 'reviewRationale', 'decidedBy']
          .every((key) => item[key] === null || typeof item[key] === 'string') ||
        !['SUBMITTED', 'APPROVED_PENDING_PROFILE', 'REJECTED'].includes(String(item['status'])) ||
        typeof item['submittedByUserId'] !== 'string' || !guidPattern.test(item['submittedByUserId']) ||
        typeof item['submittedAt'] !== 'string' || !Number.isFinite(Date.parse(item['submittedAt'])) ||
        (item['decisionRequestId'] !== null &&
          (typeof item['decisionRequestId'] !== 'string' || !guidPattern.test(item['decisionRequestId']))) ||
        (item['decidedAt'] !== null && (typeof item['decidedAt'] !== 'string' || !Number.isFinite(Date.parse(item['decidedAt'])))))
      throw new Error('Unsupported unlisted service request');
  }
  const actions: readonly string[] = [
    'LEAD_CREATED',
    'LEAD_QUALIFIED',
    'OPPORTUNITY_CREATED',
    'PROPOSAL_REVISION_CREATED',
    'PROPOSAL_REVIEWED',
    'PROPOSAL_MARKED_SENT',
    'PROPOSAL_ACCEPTED',
    'PROPOSAL_DECLINED',
    'CLIENT_CONVERSION_LINKED',
  ];
  for (const event of v['history']) {
    if (
      !event ||
      typeof event.id !== 'string' ||
      !guidPattern.test(event.id) ||
      typeof event.action !== 'string' ||
      !actions.includes(event.action) ||
      typeof event.occurredAt !== 'string' ||
      !Number.isFinite(Date.parse(event.occurredAt)) ||
      typeof event.actorName !== 'string' ||
      (event.actorUserId !== null &&
        (typeof event.actorUserId !== 'string' || !guidPattern.test(event.actorUserId))) ||
      typeof event.isBackfill !== 'boolean' ||
      !['fromState', 'toState', 'sourceChannel', 'ownerName', 'serviceRoute'].every(
        (k) => event[k] === null || typeof event[k] === 'string',
      ) ||
      !['ownerUserId', 'opportunityId', 'proposalId', 'clientId'].every(
        (k) => event[k] === null || (typeof event[k] === 'string' && guidPattern.test(event[k])),
      ) ||
      (event.proposalRevision !== null &&
        (typeof event.proposalRevision !== 'string' || !/^\d{1,19}$/.test(event.proposalRevision)))
    )
      throw new Error('Unsupported lead activity');
  }
  return {
    ...(v as unknown as LeadWorkspace),
    unlistedServiceRequests: unlistedRequests as UnlistedServiceRouteRequest[],
    canReviewUnlistedServices: v['canReviewUnlistedServices'] === true,
  };
}
@Component({
  selector: 'audit-opportunities',
  imports: [RouterLink, FormsModule, MatButtonModule, MatProgressBarModule, PageHeader, StatusChip, UtcTimePipe],
  host: {
    '(document:pointerdown)': 'recordFocusInteraction()',
    '(document:keydown)': 'recordFocusInteraction()',
  },
  template: `
    <nav aria-label="Lead navigation">
      <a matButton routerLink="/app/practice/leads">Leads</a>
      <a matButton routerLink="/app/practice/pipeline">Opportunity pipeline</a>
    </nav>
    <audit-page-header [title]="data()?.name ?? 'Opportunities'" eyebrow="Lead opportunities">
      <button matButton [disabled]="busy()" (click)="load()">Refresh persisted state</button>
    </audit-page-header>
    @if (loading()) {
      <mat-progress-bar mode="indeterminate" aria-label="Loading opportunities" />
    }
    @if (error()) {
      <p role="alert">{{ error() }}</p>
    }
    @if (data(); as lead) {
      <p><audit-status [value]="lead.status" /> · {{ lead.source }} · {{ lead.ownerName }} ·
        Created <time [attr.datetime]="lead.createdAt">{{ lead.createdAt | utcTime }}</time></p>
      <details class="panel">
        <summary>Lead activity</summary>
      <section #historySection tabindex="-1" aria-labelledby="lead-history-heading">
        <h2 id="lead-history-heading" class="sr-only">Lead history</h2>
        @if (lead.hasLegacyHistoryGap) {
          <p role="note">
            This lead predates retained activity history. Its original source is preserved; older actions and their
            actors could not be reconstructed. Entries marked historical show only known creation details.
          </p>
        }
        @if (lead.history.length === 0) {
          <p>No lead activity is recorded.</p>
        } @else {
          <ol>
            @for (event of lead.history; track event.id) {
              <li>
                <strong>{{ activityLabel(event.action) }}</strong>
                <time [attr.datetime]="event.occurredAt">{{ event.occurredAt | utcTime }}</time>
                <span> · {{ event.actorName }}</span>
                @if (event.fromState || event.toState) {
                  <span> · {{ event.fromState ?? '—' }} → {{ event.toState ?? '—' }}</span>
                }
                @if (event.sourceChannel) {
                  <span> · Source: {{ event.sourceChannel }}</span>
                }
                @if (event.ownerName) {
                  <span> · Owner: {{ event.ownerName }}</span>
                }
                @if (event.serviceRoute) {
                  <span> · Service: {{ event.serviceRoute }}</span>
                }
                @if (event.proposalRevision) {
                  <span> · Proposal revision {{ event.proposalRevision }}</span>
                }
                @if (event.clientId) {
                  <span> · Client identity: {{ event.clientId }}</span>
                }
                @if (event.isBackfill) {
                  <span> · Historical source details; actor not retained</span>
                }
              </li>
            }
          </ol>
          @if (lead.historyHasMore) {
            <button matButton [disabled]="busy() || loading() || historyLoading()" (click)="loadOlderHistory($event.currentTarget)">
              Load older activity
            </button>
            @if (historyLoading()) {
              <p role="status">Loading older activity…</p>
            }
            @if (historyError()) {
              <p role="alert">{{ historyError() }}</p>
            }
          }
        }
      </section>
      </details>
      @if (lead.status === 'QUALIFIED') {
        <details class="panel" [open]="discoveryOpen() || createPending()" (toggle)="onDiscoveryToggle($event)">
        <summary>Record discovery opportunity</summary>
        <p>Discovery records service scope and reporting period. Professional acceptance or continuance must be completed before proposal or quotation work.</p>
        <form (input)="discoveryEdited = true" (ngSubmit)="createOpportunity()">
          <label>Prospective client legal name
            <input name="prospectiveLegalName" [(ngModel)]="draft.prospectiveLegalName"
              (ngModelChange)="identityChanged()" required maxlength="300"
              [disabled]="busy() || createPending() || unlistedServiceCreatePending()" />
          </label>
          <label>Registration number (optional)
            <input name="registration" [(ngModel)]="draft.prospectiveRegistrationNumber"
              (ngModelChange)="identityChanged()" maxlength="64"
              [disabled]="busy() || createPending() || unlistedServiceCreatePending()" />
          </label>
          <label>Jurisdiction
            <input name="jurisdiction" [(ngModel)]="draft.prospectiveJurisdiction"
              (ngModelChange)="identityChanged()" maxlength="100"
              [disabled]="busy() || createPending() || unlistedServiceCreatePending()" />
          </label>
          <label for="opportunity-service-route">Service route</label>
          <select id="opportunity-service-route" name="route" [(ngModel)]="draft.serviceRoute" (ngModelChange)="serviceRouteChanged()"
            required [disabled]="busy() || createPending() || unlistedServiceCreatePending()">
            <option value="" disabled>Select a supported service</option>
            @for (route of lead.serviceRoutes; track route.serviceRoute) {
              <option [value]="route.serviceRoute">{{ route.heading }}</option>
            }
            <option value="__unlisted__">Other — request service review</option>
          </select>
          @if (draft.serviceRoute === unlistedServiceRoute) {
            <label>Requested service name
              <input name="requestedServiceName" [(ngModel)]="unlistedServiceName"
                (ngModelChange)="discoveryEdited = true" required maxlength="100"
                [disabled]="busy() || createPending() || unlistedServiceCreatePending()" />
            </label>
            <label>Brief service description
              <textarea name="serviceSummary" [(ngModel)]="unlistedServiceSummary"
                (ngModelChange)="discoveryEdited = true" required maxlength="4000"
                [disabled]="busy() || createPending() || unlistedServiceCreatePending()"></textarea>
            </label>
          }
          <label
            >Entity scope<textarea
              name="entity"
              [(ngModel)]="draft.entityScope"
              (ngModelChange)="entityScopeChanged()"
              required
              maxlength="10000"
              [disabled]="busy() || createPending() || unlistedServiceCreatePending()"
            ></textarea>
          </label>
          <label><input type="checkbox" name="scopeConfirmed" [(ngModel)]="draft.entityScopeConfirmed"
              [disabled]="busy() || createPending() || unlistedServiceCreatePending()" required />
            I verified the prospective client's identity and confirm this scope. Subsidiaries and additional entities are excluded unless explicitly listed above.</label>
          <label
            >Period start<input
              name="start"
              type="date"
              [(ngModel)]="draft.periodStart"
              required
              [disabled]="busy() || createPending() || unlistedServiceCreatePending()"
          /></label>
          <label
            >Period end<input
              name="end"
              type="date"
              [(ngModel)]="draft.periodEnd"
              required
              [disabled]="busy() || createPending() || unlistedServiceCreatePending()"
          /></label>
          <button matButton type="submit" [disabled]="!draft.entityScopeConfirmed || busy() || uncertain() || unlistedServiceCreatePending()">
            {{ draft.serviceRoute === unlistedServiceRoute ? 'Request Partner service review' : 'Record opportunity' }}
          </button>
        </form>
        @if (createPending() && uncertain() && recoverableCreate()) {
          <p role="alert">
            This saved opportunity request may have completed. Review the unchanged terms and
            resolve it with the same request identity.
          </p>
          <button
            matButton
            [disabled]="!draft.entityScopeConfirmed || busy()"
            (click)="resolveSavedOpportunityRequest()"
          >
            Resolve saved opportunity request
          </button>
        }
        @if (unlistedServiceCreatePending() && uncertain() && recoverableUnlistedServiceCreate()) {
          <p role="alert">This unlisted-service request may have completed. Refresh its persisted status or retry with the same request identity.</p>
          <button matButton [disabled]="busy()" (click)="resolveSavedUnlistedServiceRequest()">Resolve saved service request</button>
        }
        </details>
      }
      @if (lead.unlistedServiceRequests.length > 0) {
        <section aria-labelledby="unlisted-service-requests-heading">
          <h2 id="unlisted-service-requests-heading">Unlisted service requests</h2>
          @for (serviceRequest of lead.unlistedServiceRequests; track serviceRequest.id) {
            <article>
              <h3>{{ serviceRequest.requestedServiceName }} · {{ serviceRequest.status }}</h3>
              <p>{{ serviceRequest.serviceSummary }}</p>
              <p>Prospective client: {{ serviceRequest.prospectiveLegalName }}@if (serviceRequest.prospectiveRegistrationNumber) { · Registration {{ serviceRequest.prospectiveRegistrationNumber }} }@if (serviceRequest.prospectiveJurisdiction) { · {{ serviceRequest.prospectiveJurisdiction }} }</p>
              <p>{{ serviceRequest.entityScope }} · {{ serviceRequest.periodStart }} to {{ serviceRequest.periodEnd }}</p>
              <p>Requested by {{ serviceRequest.submittedBy }} · <time [attr.datetime]="serviceRequest.submittedAt">{{ serviceRequest.submittedAt | utcTime }}</time></p>
              @if (serviceRequest.status === 'APPROVED_PENDING_PROFILE') {
                <p role="note">A Partner approved developing a service profile. This service is not yet a supported route and cannot be used for an opportunity.</p>
              }
              @if (serviceRequest.reviewRationale) {
                <p>Partner review: {{ serviceRequest.reviewRationale }}@if (serviceRequest.decidedBy) { · {{ serviceRequest.decidedBy }} }@if (serviceRequest.decidedAt) { · <time [attr.datetime]="serviceRequest.decidedAt">{{ serviceRequest.decidedAt | utcTime }}</time> }</p>
              }
              @if (lead.canReviewUnlistedServices && serviceRequest.status === 'SUBMITTED' && serviceRequest.submittedByUserId !== currentUserId()) {
                <label [for]="'service-review-rationale-' + serviceRequest.id">Partner rationale</label>
                <textarea [id]="'service-review-rationale-' + serviceRequest.id"
                  [name]="'serviceReviewRationale-' + serviceRequest.id"
                  [(ngModel)]="serviceReviewRationales[serviceRequest.id]"
                  maxlength="2000" required [disabled]="busy() || uncertain()"></textarea>
                <button matButton [disabled]="busy() || uncertain() || !serviceReviewRationales[serviceRequest.id]?.trim()"
                  (click)="decideUnlistedServiceRequest(serviceRequest, 'APPROVE_FOR_PROFILE')">Approve for profile design</button>
                <button matButton [disabled]="busy() || uncertain() || !serviceReviewRationales[serviceRequest.id]?.trim()"
                  (click)="decideUnlistedServiceRequest(serviceRequest, 'REJECT')">Reject request</button>
              }
            </article>
          }
        </section>
      }
      <section #opportunitiesSection tabindex="-1" aria-labelledby="lead-opportunities-heading">
        <h2 id="lead-opportunities-heading">Opportunities</h2>
        @for (o of lead.opportunities; track o.id) {
          <article>
            <h3 #opportunityHeading tabindex="-1">{{ o.serviceRoute }} · {{ o.stage }}</h3>
            <p>{{ o.entityScope }}</p>
            <p>{{ o.periodStart }} to {{ o.periodEnd }}@if (o.expectedFee !== null) { · Historical expected fee {{ o.expectedFee }} {{ o.currency }} }</p>
            <p>Acceptance: {{ o.acceptanceProcess === 'CONTINUANCE' ? 'Continuance' : 'Client acceptance' }} · {{ o.acceptanceStatus }}</p>
            @if (o.proposalId) {
              <a [routerLink]="['/app/practice/proposals', o.proposalId]"
                >Open proposal revision {{ o.revision }}</a
              >
            } @else if (o.stage !== 'WON' && o.stage !== 'LOST') {
              @if (o.canPrepareCommercial) {
                <button matButton [disabled]="busy() || uncertain()" (click)="select(o)">
                Prepare initial proposal
                </button>
              } @else if (o.acceptanceClientId) {
                <a [routerLink]="['/app/clients', o.acceptanceClientId, 'assessment']"
                  [queryParams]="{ opportunityId: o.id }">Complete {{ o.acceptanceProcess === 'CONTINUANCE' ? 'continuance' : 'client acceptance' }}</a>
              }
            }
          </article>
        } @empty {
          <p>No opportunities recorded for this lead.</p>
        }
        @if (lead.opportunitiesHasMore) {
          <button matButton [disabled]="busy() || loading() || opportunitiesLoading()" (click)="loadOlderOpportunities($event.currentTarget)">
            {{ opportunitiesLoading() ? 'Loading older opportunities…' : 'Load older opportunities' }}
          </button>
        }
        @if (opportunitiesError()) {
          <p role="alert">{{ opportunitiesError() }}</p>
        }
        @if (opportunitiesLoading()) {
          <p role="status">Loading older opportunities…</p>
        }
      </section>
      @if (selected(); as o) {
        <h2>Initial proposal for {{ o.serviceRoute }}</h2>
        <p>
          Current unconditional Partner acceptance is recorded for this exact scope. Enter commercial terms below; this creates a draft requiring independent review.
        </p>
        <form (input)="proposalEdited = true" (ngSubmit)="createProposal()">
          <label
            >Service profile<input
              name="profile"
              [(ngModel)]="profile"
              (ngModelChange)="proposalReviewed = false"
              [disabled]="busy() || proposalCreatePending()"
              required
              maxlength="100"
          /></label>
          <label
            >Deliverables<textarea
              name="deliverables"
              [(ngModel)]="deliverables"
              (ngModelChange)="proposalReviewed = false"
              [disabled]="busy() || proposalCreatePending()"
              required
              maxlength="10000"
            ></textarea>
          </label>
          <label
            >Exclusions<textarea
              name="exclusions"
              [(ngModel)]="exclusions"
              (ngModelChange)="proposalReviewed = false"
              [disabled]="busy() || proposalCreatePending()"
              maxlength="10000"
            ></textarea>
          </label>
          <label
            >Dependencies<textarea
              name="dependencies"
              [(ngModel)]="dependencies"
              (ngModelChange)="proposalReviewed = false"
              [disabled]="busy() || proposalCreatePending()"
              maxlength="10000"
            ></textarea>
          </label>
          <label
            >Estimated execution timeline (required for a new quotation)<textarea
              name="timeline"
              [(ngModel)]="timeline"
              (ngModelChange)="proposalReviewed = false"
              [disabled]="busy() || proposalCreatePending()"
              maxlength="4000"
            ></textarea>
            <small>Offered to the client on the quotation. Changing it later needs a new proposal revision.</small>
          </label>
          <label>Proposal fee<input name="proposalFee" [(ngModel)]="proposalFee" inputmode="decimal"
              (ngModelChange)="proposalReviewed = false" required [disabled]="busy() || proposalCreatePending()" /></label>
          <label>Currency<input name="proposalCurrency" [(ngModel)]="proposalCurrency" maxlength="3"
              (ngModelChange)="proposalReviewed = false" required [disabled]="busy() || proposalCreatePending()" /></label>
          <label
            ><input
              type="checkbox"
              name="proposalReviewed"
              [(ngModel)]="proposalReviewed"
              [disabled]="busy()"
            />I
            reviewed the proposal terms.</label
          >
          <button matButton type="submit" [disabled]="!proposalReviewed || !exactDecimal(proposalFee) || !validCurrency(proposalCurrency) || busy() || uncertain()">
            Create initial draft
          </button>
        </form>
        @if (proposalCreatePending() && uncertain() && recoverableProposalCreate()) {
          <p role="alert">
            The saved proposal request may have completed. Review the unchanged terms and resolve it
            with the same request identity.
          </p>
          <button
            matButton
            [disabled]="!proposalReviewed || busy()"
            (click)="resolveSavedProposalRequest()"
          >
            Resolve saved proposal request
          </button>
        }
      }
    }
    <p role="status">{{ commandStatus() }}</p>
    @if (unlistedServiceReviewPending() && uncertain() && recoverableUnlistedServiceReview()) {
      <p role="alert">This Partner review may have completed. Refresh the request history or retry the unchanged decision with the same identity.</p>
      <button matButton [disabled]="busy()" (click)="resolveSavedUnlistedServiceReview()">Resolve saved Partner review</button>
    }
  `,
})
export class Opportunities {
  private readonly http = inject(HttpClient);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly session = inject(SessionService);
  private readonly drafts = inject(Drafts);
  private readonly dialog = inject(MatDialog);
  private readonly hostElement = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly renderInjector = inject(Injector);
  private readonly historySection = viewChild<ElementRef<HTMLElement>>('historySection');
  private readonly opportunitiesSection = viewChild<ElementRef<HTMLElement>>('opportunitiesSection');
  private readonly opportunityHeadings = viewChildren<ElementRef<HTMLElement>>('opportunityHeading');
  private focusInteraction = 0;
  private id = '';
  private request?: Subscription;
  private historyRequest?: Subscription;
  private opportunitiesRequest?: Subscription;
  private write?: Subscription;
  private requestId: string = crypto.randomUUID();
  private proposalRequestId: string = crypto.randomUUID();
  private savedProposalIntent: ProposalCreateIntent | null = null;
  private unlistedServiceRequestId: string = crypto.randomUUID();
  private savedUnlistedServiceIntent: UnlistedServiceCreateIntent | null = null;
  private savedUnlistedServiceReviewIntent: UnlistedServiceReviewIntent | null = null;
  private discardDialog?: MatDialogRef<UnsavedChangesDialog>;
  private fence = 0;
  readonly data = signal<LeadWorkspace | null>(null);
  readonly loading = signal(false);
  readonly error = signal('');
  readonly historyLoading = signal(false);
  readonly historyError = signal('');
  readonly opportunitiesLoading = signal(false);
  readonly opportunitiesError = signal('');
  readonly busy = signal(false);
  readonly uncertain = signal(false);
  readonly createPending = signal(false);
  readonly recoverableCreate = signal(false);
  readonly unlistedServiceCreatePending = signal(false);
  readonly recoverableUnlistedServiceCreate = signal(false);
  readonly unlistedServiceReviewPending = signal(false);
  readonly recoverableUnlistedServiceReview = signal(false);
  readonly proposalCreatePending = signal(false);
  readonly recoverableProposalCreate = signal(false);
  readonly commandStatus = signal('');
  readonly selected = signal<Opportunity | null>(null);
  readonly discoveryOpen = signal(false);
  readonly unlistedServiceRoute = '__unlisted__';
  unlistedServiceName = '';
  unlistedServiceSummary = '';
  serviceReviewRationales: Record<string, string> = {};
  discoveryEdited = false;
  proposalEdited = false;
  draft = {
    prospectiveLegalName: '',
    prospectiveRegistrationNumber: '',
    prospectiveJurisdiction: 'Qatar',
    serviceRoute: '',
    entityScope: '',
    entityScopeConfirmed: false,
    periodStart: '',
    periodEnd: '',
  };
  proposalReviewed = false;
  profile = '';
  deliverables = '';
  exclusions = '';
  dependencies = '';
  timeline = '';
  proposalFee = '';
  proposalCurrency = '';
  private entityScopeManuallyEdited = false;
  recordFocusInteraction(): void { this.focusInteraction++; }
  private historyFocusOrigin(trigger?: EventTarget | null): HistoryFocusOrigin | null {
    const host = this.hostElement.nativeElement;
    const document = host.ownerDocument;
    if (!(trigger instanceof HTMLButtonElement) || !host.contains(trigger) ||
        (document.activeElement !== trigger && document.activeElement !== document.body)) return null;
    return { element: trigger, interaction: this.focusInteraction };
  }
  private focusHistorySection(origin: HistoryFocusOrigin, owner: number): void {
    afterNextRender(() => {
      const document = this.hostElement.nativeElement.ownerDocument;
      if (owner !== this.fence || origin.interaction !== this.focusInteraction ||
          (document.activeElement !== origin.element && document.activeElement !== document.body)) return;
      this.historySection()?.nativeElement.focus();
    }, { injector: this.renderInjector });
  }
  constructor() {
    const route = this.route.paramMap.subscribe((p) => {
      this.reset();
      this.id = p.get('id') ?? '';
      this.restorePendingIntent();
      this.restorePendingProposalIntent();
      this.restorePendingUnlistedServiceIntent();
      this.restorePendingUnlistedServiceReviewIntent();
      this.load();
    });
    effect(() => {
      this.session.invalidation();
      const staff = this.session.current()?.staff;
      untracked(() => {
        this.reset();
        if (staff) {
          this.restorePendingIntent();
          this.restorePendingProposalIntent();
          this.restorePendingUnlistedServiceIntent();
          this.restorePendingUnlistedServiceReviewIntent();
          this.load();
        }
      });
    });
    inject(DestroyRef).onDestroy(() => {
      this.fence++;
      this.discardDialog?.close();
      route.unsubscribe();
      this.request?.unsubscribe();
      this.historyRequest?.unsubscribe();
      this.opportunitiesRequest?.unsubscribe();
      this.write?.unsubscribe();
    });
  }
  private reset(): void {
    this.fence++;
    this.discardDialog?.close();
    this.request?.unsubscribe();
    this.historyRequest?.unsubscribe();
    this.opportunitiesRequest?.unsubscribe();
    this.historyLoading.set(false);
    this.historyError.set('');
    this.opportunitiesLoading.set(false);
    this.opportunitiesError.set('');
    this.loading.set(false);
    this.error.set('');
    this.write?.unsubscribe();
    this.data.set(null);
    this.selected.set(null);
    this.discoveryOpen.set(false);
    this.discoveryEdited = this.proposalEdited = false;
    this.busy.set(false);
    this.uncertain.set(false);
    this.createPending.set(false);
    this.recoverableCreate.set(false);
    this.unlistedServiceCreatePending.set(false);
    this.recoverableUnlistedServiceCreate.set(false);
    this.unlistedServiceReviewPending.set(false);
    this.recoverableUnlistedServiceReview.set(false);
    this.proposalCreatePending.set(false);
    this.recoverableProposalCreate.set(false);
    this.savedProposalIntent = null;
    this.savedUnlistedServiceIntent = null;
    this.savedUnlistedServiceReviewIntent = null;
    this.commandStatus.set('');
    this.proposalReviewed = false;
    this.profile = this.deliverables = this.exclusions = this.dependencies = this.timeline = '';
    this.proposalFee = this.proposalCurrency = '';
    this.unlistedServiceName = this.unlistedServiceSummary = '';
    this.serviceReviewRationales = {};
    this.entityScopeManuallyEdited = false;
    this.draft = {
      prospectiveLegalName: '',
      prospectiveRegistrationNumber: '',
      prospectiveJurisdiction: 'Qatar',
      serviceRoute: '',
      entityScope: '',
      entityScopeConfirmed: false,
      periodStart: '',
      periodEnd: '',
    };
    this.requestId = crypto.randomUUID();
    this.proposalRequestId = crypto.randomUUID();
    this.unlistedServiceRequestId = crypto.randomUUID();
  }
  async select(o: Opportunity): Promise<void> {
    if (this.busy() || this.proposalCreatePending() || !o.canPrepareCommercial || this.selected()?.id === o.id) return;
    if (this.proposalEdited && !await this.confirmDiscard()) return;
    this.selected.set(o);
    this.discoveryOpen.set(false);
    this.proposalEdited = false;
    this.proposalReviewed = false;
    this.profile = this.deliverables = this.exclusions = this.dependencies = this.timeline = '';
    this.proposalFee = '';
    this.proposalCurrency = '';
  }
  onDiscoveryToggle(event: Event): void {
    if (!(event.target instanceof HTMLDetailsElement)) return;
    event.target.open ||= this.createPending() || this.unlistedServiceCreatePending();
    this.discoveryOpen.set(event.target.open);
  }
  confirmNavigation(): boolean | Promise<boolean> {
    if (this.busy()) return false;
    return !this.hasUnsubmittedEdits() || this.confirmDiscard();
  }
  @HostListener('window:beforeunload', ['$event'])
  beforeUnload(event: BeforeUnloadEvent): void {
    if (!this.busy() && !this.hasUnsubmittedEdits()) return;
    event.preventDefault();
    event.returnValue = '';
  }
  private hasUnsubmittedEdits(): boolean {
    return (this.discoveryEdited && !this.createPending() && !this.unlistedServiceCreatePending()) ||
      (this.proposalEdited && !this.proposalCreatePending());
  }
  private async confirmDiscard(): Promise<boolean> {
    if (this.discardDialog) return false;
    const fence = this.fence;
    const dialog = this.dialog.open(UnsavedChangesDialog, { data: { allowSave: false } });
    this.discardDialog = dialog;
    const choice = await firstValueFrom(dialog.afterClosed());
    this.discardDialog = undefined;
    return fence === this.fence && !this.busy() && choice === 'discard';
  }
  validCurrency(value: string): boolean { return /^[A-Z]{3}$/.test(value); }
  exactDecimal(value: string): boolean { return exactDecimal(value); }
  private generatedScope(): string {
    const route = this.data()?.serviceRoutes.find((x) => x.serviceRoute === this.draft.serviceRoute);
    return route?.entityScopeTemplate.replaceAll('{clientName}', this.draft.prospectiveLegalName.trim()) ?? '';
  }
  private refreshGeneratedScope(): void {
    if (!this.entityScopeManuallyEdited) this.draft.entityScope = this.generatedScope();
    this.draft.entityScopeConfirmed = false;
  }
  serviceRouteChanged(): void {
    this.refreshGeneratedScope();
  }
  identityChanged(): void {
    this.refreshGeneratedScope();
  }
  entityScopeChanged(): void {
    this.entityScopeManuallyEdited = true;
    this.draft.entityScopeConfirmed = false;
  }
  activityLabel(action: LeadActivityAction): string {
    return {
      LEAD_CREATED: 'Lead created',
      LEAD_QUALIFIED: 'Lead qualified',
      OPPORTUNITY_CREATED: 'Service interest recorded',
      PROPOSAL_REVISION_CREATED: 'Proposal revision created',
      PROPOSAL_REVIEWED: 'Proposal entered internal review',
      PROPOSAL_MARKED_SENT: 'Proposal marked sent',
      PROPOSAL_ACCEPTED: 'Proposal response accepted',
      PROPOSAL_DECLINED: 'Proposal declined',
      CLIENT_CONVERSION_LINKED: 'Client conversion linked',
    }[action];
  }
  createOpportunity(): void {
    if (this.draft.serviceRoute === this.unlistedServiceRoute) {
      this.createUnlistedServiceRequest();
      return;
    }
    if (
      !this.data() ||
      !this.draft.prospectiveLegalName.trim() ||
      !this.draft.serviceRoute ||
      !this.data()!.serviceRoutes.some((route) => route.serviceRoute === this.draft.serviceRoute) ||
      !this.draft.entityScope.trim() ||
      !this.draft.entityScopeConfirmed ||
      this.busy() ||
      this.uncertain() ||
      this.createPending()
    ) {
      this.commandStatus.set('Confirm the client identity, jurisdiction, service, entity scope and reporting period. Pricing is recorded after acceptance.');
      return;
    }
    const intent: OpportunityCreateIntent = {
      leadId: this.id,
      requestId: this.requestId,
      serviceRoute: this.draft.serviceRoute,
      prospectiveLegalName: this.draft.prospectiveLegalName.trim(),
      prospectiveRegistrationNumber: this.draft.prospectiveRegistrationNumber.trim() || null,
      prospectiveJurisdiction: this.draft.prospectiveJurisdiction.trim() || null,
      entityScope: this.draft.entityScope.trim(),
      entityScopeConfirmed: true,
      entityScopeManuallyEdited: this.entityScopeManuallyEdited,
      periodStart: this.draft.periodStart,
      periodEnd: this.draft.periodEnd,
      submissionPending: true,
    };
    if (!this.persistIntent(intent)) {
      this.commandStatus.set(
        'The opportunity was not sent because this browser could not save its recovery identity.',
      );
      return;
    }
    this.createPending.set(true);
    this.recoverableCreate.set(false);
    this.sendOpportunityIntent(intent);
  }
  currentUserId(): string { return this.session.current()?.userId ?? ''; }
  private createUnlistedServiceRequest(): void {
    if (
      !this.data() || !this.draft.prospectiveLegalName.trim() ||
      !this.unlistedServiceName.trim() || !this.unlistedServiceSummary.trim() ||
      !this.draft.entityScope.trim() || !this.draft.entityScopeConfirmed ||
      !this.draft.periodStart || !this.draft.periodEnd || this.busy() || this.uncertain() ||
      this.unlistedServiceCreatePending()
    ) {
      this.commandStatus.set('Complete the requested service name, description, prospective client, scope and reporting period before requesting Partner review.');
      return;
    }
    const actorUserId = this.currentUserId();
    if (!guidPattern.test(actorUserId)) return;
    const intent: UnlistedServiceCreateIntent = {
      leadId: this.id,
      requestId: this.unlistedServiceRequestId,
      actorUserId,
      requestedServiceName: this.unlistedServiceName.trim(),
      serviceSummary: this.unlistedServiceSummary.trim(),
      prospectiveLegalName: this.draft.prospectiveLegalName.trim(),
      prospectiveRegistrationNumber: this.draft.prospectiveRegistrationNumber.trim() || null,
      prospectiveJurisdiction: this.draft.prospectiveJurisdiction.trim() || null,
      entityScope: this.draft.entityScope.trim(),
      entityScopeConfirmed: true,
      periodStart: this.draft.periodStart,
      periodEnd: this.draft.periodEnd,
      submissionPending: true,
    };
    if (!this.persistUnlistedServiceIntent(intent)) {
      this.commandStatus.set('The service request was not sent because this browser could not save its recovery identity.');
      return;
    }
    this.savedUnlistedServiceIntent = intent;
    this.unlistedServiceCreatePending.set(true);
    this.recoverableUnlistedServiceCreate.set(false);
    this.sendUnlistedServiceIntent(intent);
  }
  resolveSavedUnlistedServiceRequest(): void {
    const intent = this.savedUnlistedServiceIntent;
    const saved = this.drafts.load(this.unlistedServiceIntentScope(), Opportunities.validUnlistedServiceIntent);
    if (!intent || !saved || !this.unlistedServiceCreatePending() ||
        !this.recoverableUnlistedServiceCreate() || !this.sameUnlistedServiceIntent(saved, intent) ||
        !this.sameUnlistedServiceIntent(this.currentUnlistedServiceIntent(), intent)) {
      this.commandStatus.set('The unchanged saved service request could not be verified. No retry was sent.');
      return;
    }
    this.sendUnlistedServiceIntent(saved);
  }
  private unlistedServiceIntentScope(): string { return 'commercial-unlisted-service-create:' + this.id; }
  private currentUnlistedServiceIntent(): UnlistedServiceCreateIntent {
    return {
      leadId: this.id,
      requestId: this.unlistedServiceRequestId,
      actorUserId: this.currentUserId(),
      requestedServiceName: this.unlistedServiceName.trim(),
      serviceSummary: this.unlistedServiceSummary.trim(),
      prospectiveLegalName: this.draft.prospectiveLegalName.trim(),
      prospectiveRegistrationNumber: this.draft.prospectiveRegistrationNumber.trim() || null,
      prospectiveJurisdiction: this.draft.prospectiveJurisdiction.trim() || null,
      entityScope: this.draft.entityScope.trim(),
      entityScopeConfirmed: this.draft.entityScopeConfirmed,
      periodStart: this.draft.periodStart,
      periodEnd: this.draft.periodEnd,
      submissionPending: true,
    };
  }
  private sameUnlistedServiceIntent(a: UnlistedServiceCreateIntent, b: UnlistedServiceCreateIntent): boolean {
    return a.leadId === b.leadId && a.requestId === b.requestId && a.actorUserId === b.actorUserId &&
      a.requestedServiceName === b.requestedServiceName && a.serviceSummary === b.serviceSummary &&
      a.prospectiveLegalName === b.prospectiveLegalName &&
      a.prospectiveRegistrationNumber === b.prospectiveRegistrationNumber &&
      a.prospectiveJurisdiction === b.prospectiveJurisdiction && a.entityScope === b.entityScope &&
      a.entityScopeConfirmed === b.entityScopeConfirmed && a.periodStart === b.periodStart &&
      a.periodEnd === b.periodEnd && a.submissionPending === b.submissionPending;
  }
  private persistUnlistedServiceIntent(intent: UnlistedServiceCreateIntent): boolean {
    this.drafts.save(this.unlistedServiceIntentScope(), intent);
    const saved = this.drafts.load(this.unlistedServiceIntentScope(), Opportunities.validUnlistedServiceIntent);
    return !!saved && this.sameUnlistedServiceIntent(saved, intent);
  }
  private restorePendingUnlistedServiceIntent(): void {
    const saved = this.drafts.load(this.unlistedServiceIntentScope(), Opportunities.validUnlistedServiceIntent);
    if (!saved || saved.leadId !== this.id) return;
    this.unlistedServiceRequestId = saved.requestId;
    this.savedUnlistedServiceIntent = saved;
    this.draft = {
      prospectiveLegalName: saved.prospectiveLegalName,
      prospectiveRegistrationNumber: saved.prospectiveRegistrationNumber ?? '',
      prospectiveJurisdiction: saved.prospectiveJurisdiction ?? '',
      serviceRoute: this.unlistedServiceRoute,
      entityScope: saved.entityScope,
      entityScopeConfirmed: saved.entityScopeConfirmed,
      periodStart: saved.periodStart,
      periodEnd: saved.periodEnd,
    };
    this.unlistedServiceName = saved.requestedServiceName;
    this.unlistedServiceSummary = saved.serviceSummary;
    this.discoveryOpen.set(true);
    this.discoveryEdited = false;
    this.unlistedServiceCreatePending.set(true);
    this.recoverableUnlistedServiceCreate.set(false);
    this.uncertain.set(true);
    this.commandStatus.set('Checking the saved unlisted-service request before allowing a retry.');
  }
  private static validUnlistedServiceIntent(value: unknown): UnlistedServiceCreateIntent | null {
    if (!value || typeof value !== 'object' || Array.isArray(value)) return null;
    const v = value as Record<string, unknown>;
    const text = (key: string, max: number) => typeof v[key] === 'string' &&
      (v[key] as string).length <= max ? (v[key] as string) : null;
    const leadId = text('leadId', 36), requestId = text('requestId', 36), actorUserId = text('actorUserId', 36);
    const requestedServiceName = text('requestedServiceName', 100), serviceSummary = text('serviceSummary', 4000);
    const prospectiveLegalName = text('prospectiveLegalName', 300), entityScope = text('entityScope', 10000);
    const prospectiveRegistrationNumber = v['prospectiveRegistrationNumber'] === null ? null : text('prospectiveRegistrationNumber', 64);
    const prospectiveJurisdiction = v['prospectiveJurisdiction'] === null ? null : text('prospectiveJurisdiction', 100);
    const periodStart = text('periodStart', 10), periodEnd = text('periodEnd', 10);
    if (!leadId || !guidPattern.test(leadId) || !requestId || !guidPattern.test(requestId) ||
        !actorUserId || !guidPattern.test(actorUserId) || !requestedServiceName?.trim() ||
        !serviceSummary?.trim() || !prospectiveLegalName?.trim() || entityScope === null ||
        (prospectiveRegistrationNumber !== null && !prospectiveRegistrationNumber) ||
        (prospectiveJurisdiction !== null && !prospectiveJurisdiction) ||
        v['entityScopeConfirmed'] !== true || !periodStart || periodStart.length !== 10 ||
        !periodEnd || periodEnd.length !== 10 || v['submissionPending'] !== true) return null;
    return {
      leadId, requestId, actorUserId, requestedServiceName, serviceSummary, prospectiveLegalName,
      prospectiveRegistrationNumber, prospectiveJurisdiction, entityScope, entityScopeConfirmed: true,
      periodStart, periodEnd, submissionPending: true,
    };
  }
  private sendUnlistedServiceIntent(intent: UnlistedServiceCreateIntent): void {
    if (!this.data() || this.busy()) return;
    if (intent.actorUserId !== this.currentUserId()) {
      this.uncertain.set(true);
      this.recoverableUnlistedServiceCreate.set(false);
      this.commandStatus.set('The saved request belongs to another staff identity. Sign in as the original requester to resolve it.');
      return;
    }
    const fence = this.fence;
    this.busy.set(true);
    this.uncertain.set(false);
    this.commandStatus.set('Submitting the unlisted-service request for Partner review…');
    this.write = this.http.post<unknown>('/api/ui/leads/' + intent.leadId + '/unlisted-service-requests', {
      requestId: intent.requestId,
      requestedServiceName: intent.requestedServiceName,
      serviceSummary: intent.serviceSummary,
      prospectiveLegalName: intent.prospectiveLegalName,
      prospectiveRegistrationNumber: intent.prospectiveRegistrationNumber,
      prospectiveJurisdiction: intent.prospectiveJurisdiction,
      entityScope: intent.entityScope,
      periodStart: intent.periodStart,
      periodEnd: intent.periodEnd,
    }).pipe(timeout(15000)).subscribe({
      next: (value) => {
        if (fence !== this.fence) return;
        this.busy.set(false);
        const result = value as { id?: unknown };
        if (typeof result?.id !== 'string' || !guidPattern.test(result.id)) {
          this.uncertain.set(true);
          this.recoverableUnlistedServiceCreate.set(true);
          this.commandStatus.set('The service request response was not confirmed. Resolve the saved request before continuing.');
          return;
        }
        this.commandStatus.set('Unlisted service submitted for authorized Partner review.');
        this.load();
      },
      error: (failure) => {
        if (fence !== this.fence) return;
        this.busy.set(false);
        if (failure.status >= 400 && failure.status < 500 && failure.status !== 409) {
          this.clearUnlistedServiceIntent();
          this.uncertain.set(false);
          this.commandStatus.set('Service request was refused. Review the current form and staff access.');
        } else {
          this.uncertain.set(true);
          this.recoverableUnlistedServiceCreate.set(true);
          this.commandStatus.set('Service request outcome is unconfirmed. Refresh persisted state before retrying.');
        }
        if (failure.status === 401) this.session.clear();
      },
    });
  }
  private reconcileUnlistedServiceIntent(workspace: LeadWorkspace): void {
    const intent = this.savedUnlistedServiceIntent;
    if (!intent) return;
    const persisted = workspace.unlistedServiceRequests.find((item) => item.requestId === intent.requestId);
    if (persisted) {
      const exact = persisted.requestedServiceName === intent.requestedServiceName &&
        persisted.serviceSummary === intent.serviceSummary && persisted.prospectiveLegalName === intent.prospectiveLegalName &&
        persisted.prospectiveRegistrationNumber === intent.prospectiveRegistrationNumber &&
        persisted.prospectiveJurisdiction === intent.prospectiveJurisdiction && persisted.entityScope === intent.entityScope &&
        persisted.periodStart === intent.periodStart && persisted.periodEnd === intent.periodEnd &&
        persisted.submittedByUserId === intent.actorUserId;
      if (exact) {
        this.clearUnlistedServiceIntent();
        this.uncertain.set(false);
        this.commandStatus.set('Persisted unlisted-service request found. Current Partner review status is shown below.');
      } else {
        this.uncertain.set(true);
        this.recoverableUnlistedServiceCreate.set(false);
        this.commandStatus.set('This request identity is already bound to different details. No retry was sent.');
      }
      return;
    }
    this.recoverableUnlistedServiceCreate.set(intent.actorUserId === this.currentUserId());
    this.uncertain.set(true);
    this.commandStatus.set(intent.actorUserId === this.currentUserId()
      ? 'No saved request was found. Review the unchanged details before retrying with the same identity.'
      : 'No saved request was found. Sign in as the original requester before resolving this request.');
  }
  private clearUnlistedServiceIntent(): void {
    this.drafts.clear(this.unlistedServiceIntentScope());
    this.savedUnlistedServiceIntent = null;
    this.unlistedServiceCreatePending.set(false);
    this.recoverableUnlistedServiceCreate.set(false);
    this.unlistedServiceRequestId = crypto.randomUUID();
  }
  decideUnlistedServiceRequest(
    item: UnlistedServiceRouteRequest,
    decision: UnlistedServiceReviewIntent['decision'],
  ): void {
    const rationale = this.serviceReviewRationales[item.id]?.trim() ?? '';
    const actorUserId = this.currentUserId();
    if (!this.data()?.canReviewUnlistedServices || item.status !== 'SUBMITTED' ||
        item.submittedByUserId === actorUserId || !rationale || rationale.length > 2000 ||
        !guidPattern.test(actorUserId) || this.busy() || this.uncertain()) return;
    const intent: UnlistedServiceReviewIntent = {
      requestId: crypto.randomUUID(), actorUserId, serviceRouteRequestId: item.id,
      decision, rationale, submissionPending: true,
    };
    if (!this.persistUnlistedServiceReviewIntent(intent)) {
      this.commandStatus.set('The Partner review was not sent because this browser could not save its recovery identity.');
      return;
    }
    this.savedUnlistedServiceReviewIntent = intent;
    this.unlistedServiceReviewPending.set(true);
    this.recoverableUnlistedServiceReview.set(false);
    this.sendUnlistedServiceReviewIntent(intent);
  }
  private unlistedServiceReviewIntentScope(): string { return 'commercial-unlisted-service-review:' + this.id; }
  private static validUnlistedServiceReviewIntent(value: unknown): UnlistedServiceReviewIntent | null {
    if (!value || typeof value !== 'object' || Array.isArray(value)) return null;
    const v = value as Record<string, unknown>;
    const isGuid = (key: string) => typeof v[key] === 'string' && guidPattern.test(v[key] as string);
    if (!isGuid('requestId') || !isGuid('actorUserId') || !isGuid('serviceRouteRequestId') ||
        !['APPROVE_FOR_PROFILE', 'REJECT'].includes(String(v['decision'])) ||
        typeof v['rationale'] !== 'string' || !v['rationale'].trim() || v['rationale'].length > 2000 ||
        v['submissionPending'] !== true) return null;
    return {
      requestId: v['requestId'] as string, actorUserId: v['actorUserId'] as string,
      serviceRouteRequestId: v['serviceRouteRequestId'] as string,
      decision: v['decision'] as UnlistedServiceReviewIntent['decision'],
      rationale: v['rationale'] as string, submissionPending: true,
    };
  }
  private sameUnlistedServiceReviewIntent(a: UnlistedServiceReviewIntent, b: UnlistedServiceReviewIntent): boolean {
    return a.requestId === b.requestId && a.actorUserId === b.actorUserId &&
      a.serviceRouteRequestId === b.serviceRouteRequestId && a.decision === b.decision &&
      a.rationale === b.rationale && a.submissionPending === b.submissionPending;
  }
  private persistUnlistedServiceReviewIntent(intent: UnlistedServiceReviewIntent): boolean {
    this.drafts.save(this.unlistedServiceReviewIntentScope(), intent);
    const saved = this.drafts.load(this.unlistedServiceReviewIntentScope(), Opportunities.validUnlistedServiceReviewIntent);
    return !!saved && this.sameUnlistedServiceReviewIntent(saved, intent);
  }
  private restorePendingUnlistedServiceReviewIntent(): void {
    const saved = this.drafts.load(this.unlistedServiceReviewIntentScope(), Opportunities.validUnlistedServiceReviewIntent);
    if (!saved) return;
    this.savedUnlistedServiceReviewIntent = saved;
    this.serviceReviewRationales[saved.serviceRouteRequestId] = saved.rationale;
    this.unlistedServiceReviewPending.set(true);
    this.recoverableUnlistedServiceReview.set(false);
    this.uncertain.set(true);
    this.commandStatus.set('Checking the saved Partner review before allowing another decision.');
  }
  private sendUnlistedServiceReviewIntent(intent: UnlistedServiceReviewIntent): void {
    if (!this.data() || this.busy()) return;
    if (intent.actorUserId !== this.currentUserId()) {
      this.uncertain.set(true);
      this.recoverableUnlistedServiceReview.set(false);
      this.commandStatus.set('This saved review belongs to another Partner identity. Sign in as the original reviewer to resolve it.');
      return;
    }
    const fence = this.fence;
    this.busy.set(true);
    this.uncertain.set(false);
    this.commandStatus.set('Saving the Partner service review…');
    this.write = this.http.post<unknown>('/api/ui/unlisted-service-requests/' + intent.serviceRouteRequestId + '/decision', {
      requestId: intent.requestId, decision: intent.decision, rationale: intent.rationale,
    }).pipe(timeout(15000)).subscribe({
      next: (value) => {
        if (fence !== this.fence) return;
        this.busy.set(false);
        const result = value as { id?: unknown };
        if (typeof result?.id !== 'string' || !guidPattern.test(result.id)) {
          this.uncertain.set(true);
          this.recoverableUnlistedServiceReview.set(true);
          this.commandStatus.set('The Partner review response was not confirmed. Resolve the saved decision before continuing.');
          return;
        }
        this.commandStatus.set('Partner review recorded.');
        this.load();
      },
      error: (failure) => {
        if (fence !== this.fence) return;
        this.busy.set(false);
        if (failure.status >= 400 && failure.status < 500 && failure.status !== 409) {
          this.clearUnlistedServiceReviewIntent();
          this.uncertain.set(false);
          this.commandStatus.set('Partner review was refused. Refresh the request and confirm your review authority.');
        } else {
          this.uncertain.set(true);
          this.recoverableUnlistedServiceReview.set(true);
          this.commandStatus.set('Partner review outcome is unconfirmed. Refresh persisted state before retrying.');
        }
        if (failure.status === 401) this.session.clear();
      },
    });
  }
  resolveSavedUnlistedServiceReview(): void {
    const intent = this.savedUnlistedServiceReviewIntent;
    const saved = this.drafts.load(this.unlistedServiceReviewIntentScope(), Opportunities.validUnlistedServiceReviewIntent);
    if (!intent || !saved || !this.sameUnlistedServiceReviewIntent(saved, intent) ||
        !this.recoverableUnlistedServiceReview() || !this.unlistedServiceReviewPending() ||
        intent.actorUserId !== this.currentUserId()) return;
    this.sendUnlistedServiceReviewIntent(saved);
  }
  private reconcileUnlistedServiceReviewIntent(workspace: LeadWorkspace): void {
    const intent = this.savedUnlistedServiceReviewIntent;
    if (!intent) return;
    const item = workspace.unlistedServiceRequests.find((entry) => entry.id === intent.serviceRouteRequestId);
    if (item?.decisionRequestId === intent.requestId) {
      const expectedStatus = intent.decision === 'APPROVE_FOR_PROFILE' ? 'APPROVED_PENDING_PROFILE' : 'REJECTED';
      if (item.status === expectedStatus && item.reviewRationale === intent.rationale) {
        this.clearUnlistedServiceReviewIntent();
        this.uncertain.set(false);
        this.commandStatus.set('Persisted Partner decision found. Its final disposition is shown below.');
      } else {
        this.uncertain.set(true);
        this.recoverableUnlistedServiceReview.set(false);
        this.commandStatus.set('This review identity is already bound to a different disposition. No retry was sent.');
      }
      return;
    }
    this.recoverableUnlistedServiceReview.set(item?.status === 'SUBMITTED' && intent.actorUserId === this.currentUserId());
    this.uncertain.set(true);
    this.commandStatus.set(this.recoverableUnlistedServiceReview()
      ? 'No saved Partner decision was found. The unchanged review can be resolved with its original identity.'
      : 'The saved review cannot be retried under the current staff identity or request status.');
  }
  private clearUnlistedServiceReviewIntent(): void {
    this.drafts.clear(this.unlistedServiceReviewIntentScope());
    this.savedUnlistedServiceReviewIntent = null;
    this.unlistedServiceReviewPending.set(false);
    this.recoverableUnlistedServiceReview.set(false);
  }
  resolveSavedOpportunityRequest(): void {
    if (
      !this.data() ||
      this.busy() ||
      !this.createPending() ||
      !this.recoverableCreate()
    )
      return;
    const saved = this.drafts.load(this.intentScope(), Opportunities.validIntent);
    if (
      !saved ||
      saved.leadId !== this.id ||
      saved.requestId !== this.requestId ||
      !this.sameIntent(saved, this.currentIntent())
    ) {
      this.commandStatus.set(
        'The saved recovery details could not be verified. No retry was sent; refresh the page or contact an administrator.',
      );
      return;
    }
    this.sendOpportunityIntent(saved);
  }
  private static validIntent(value: unknown): OpportunityCreateIntent | null {
    if (!value || typeof value !== 'object') return null;
    const v = value as Record<string, unknown>;
    const text = (key: string, max: number) =>
      typeof v[key] === 'string' && (v[key] as string).length <= max ? (v[key] as string) : null;
    const leadId = text('leadId', 36),
      requestId = text('requestId', 36);
    const serviceRoute = text('serviceRoute', 100),
      entityScope = text('entityScope', 10000);
    const periodStart = text('periodStart', 10),
      periodEnd = text('periodEnd', 10);
    const prospectiveLegalName = text('prospectiveLegalName', 300),
      prospectiveRegistrationNumber = v['prospectiveRegistrationNumber'] === null ? null : text('prospectiveRegistrationNumber', 64),
      prospectiveJurisdiction = v['prospectiveJurisdiction'] === null ? null : text('prospectiveJurisdiction', 100);
    if (
      !leadId ||
      !guidPattern.test(leadId) ||
      !requestId ||
      !guidPattern.test(requestId) ||
      serviceRoute === null ||
      !prospectiveLegalName?.trim() ||
      (prospectiveRegistrationNumber !== null && !prospectiveRegistrationNumber) ||
      (prospectiveJurisdiction !== null && !prospectiveJurisdiction) ||
      entityScope === null ||
      v['entityScopeConfirmed'] !== true ||
      typeof v['entityScopeManuallyEdited'] !== 'boolean' ||
      periodStart === null ||
      periodEnd === null ||
      v['submissionPending'] !== true
    )
      return null;
    return {
      leadId,
      requestId,
      serviceRoute,
      prospectiveLegalName,
      prospectiveRegistrationNumber,
      prospectiveJurisdiction,
      entityScope,
      entityScopeConfirmed: true,
      entityScopeManuallyEdited: v['entityScopeManuallyEdited'],
      periodStart,
      periodEnd,
      submissionPending: true,
    };
  }
  private intentScope(): string {
    return 'commercial-opportunity-create:' + this.id;
  }
  private currentIntent(): OpportunityCreateIntent {
    return {
      leadId: this.id,
      requestId: this.requestId,
      serviceRoute: this.draft.serviceRoute,
      prospectiveLegalName: this.draft.prospectiveLegalName.trim(),
      prospectiveRegistrationNumber: this.draft.prospectiveRegistrationNumber.trim() || null,
      prospectiveJurisdiction: this.draft.prospectiveJurisdiction.trim() || null,
      entityScope: this.draft.entityScope.trim(),
      entityScopeConfirmed: this.draft.entityScopeConfirmed,
      entityScopeManuallyEdited: this.entityScopeManuallyEdited,
      periodStart: this.draft.periodStart,
      periodEnd: this.draft.periodEnd,
      submissionPending: true,
    };
  }
  private sameIntent(a: OpportunityCreateIntent, b: OpportunityCreateIntent): boolean {
    return (
      a.leadId === b.leadId &&
      a.requestId === b.requestId &&
      a.serviceRoute === b.serviceRoute &&
      a.prospectiveLegalName === b.prospectiveLegalName &&
      a.prospectiveRegistrationNumber === b.prospectiveRegistrationNumber &&
      a.prospectiveJurisdiction === b.prospectiveJurisdiction &&
      a.entityScope === b.entityScope &&
      a.entityScopeConfirmed === b.entityScopeConfirmed &&
      a.entityScopeManuallyEdited === b.entityScopeManuallyEdited &&
      a.periodStart === b.periodStart &&
      a.periodEnd === b.periodEnd &&
      a.submissionPending === b.submissionPending
    );
  }
  private persistIntent(intent: OpportunityCreateIntent): boolean {
    this.drafts.save(this.intentScope(), intent);
    const saved = this.drafts.load(this.intentScope(), Opportunities.validIntent);
    return !!saved && this.sameIntent(saved, intent);
  }
  private restorePendingIntent(): void {
    const saved = this.drafts.load(this.intentScope(), Opportunities.validIntent);
    if (!saved || saved.leadId !== this.id) return;
    this.requestId = saved.requestId;
    this.draft = {
      prospectiveLegalName: saved.prospectiveLegalName,
      prospectiveRegistrationNumber: saved.prospectiveRegistrationNumber ?? '',
      prospectiveJurisdiction: saved.prospectiveJurisdiction ?? '',
      serviceRoute: saved.serviceRoute,
      entityScope: saved.entityScope,
      entityScopeConfirmed: saved.entityScopeConfirmed,
      periodStart: saved.periodStart,
      periodEnd: saved.periodEnd,
    };
    this.entityScopeManuallyEdited = saved.entityScopeManuallyEdited;
    this.createPending.set(true);
    this.recoverableCreate.set(true);
    this.uncertain.set(true);
    this.commandStatus.set(
      'A saved opportunity request needs resolution. Review its unchanged terms to retry safely.',
    );
  }
  private sendOpportunityIntent(intent: OpportunityCreateIntent): void {
    if (this.busy()) return;
    const fence = this.fence;
    this.busy.set(true);
    this.uncertain.set(false);
    this.commandStatus.set('Saving reviewed opportunity terms…');
    this.write = this.http
      .post<unknown>('/api/ui/leads/' + intent.leadId + '/opportunities', {
        requestId: intent.requestId,
        serviceRoute: intent.serviceRoute,
        prospectiveLegalName: intent.prospectiveLegalName,
        prospectiveRegistrationNumber: intent.prospectiveRegistrationNumber,
        prospectiveJurisdiction: intent.prospectiveJurisdiction,
        entityScope: intent.entityScope,
        entityScopeConfirmed: intent.entityScopeConfirmed,
        periodStart: intent.periodStart,
        periodEnd: intent.periodEnd,
      })
      .pipe(timeout(15000))
      .subscribe({
        next: (value) => {
          if (fence !== this.fence) return;
          this.busy.set(false);
          const result = value as { id?: unknown };
          if (
            typeof result?.id !== 'string' ||
            result.id.toLowerCase() !== intent.requestId.toLowerCase()
          ) {
            this.uncertain.set(true);
            this.recoverableCreate.set(true);
            this.commandStatus.set(
              'The response did not confirm the saved request identity. Resolve the saved request before continuing.',
            );
            return;
          }
          this.drafts.clear(this.intentScope());
          this.createPending.set(false);
          this.recoverableCreate.set(false);
          this.discoveryEdited = false;
          this.requestId = crypto.randomUUID();
          this.commandStatus.set('Opportunity recorded.');
          this.load();
        },
        error: (failure) => {
          if (fence !== this.fence) return;
          this.busy.set(false);
          if (failure.status >= 400 && failure.status < 500) {
            this.drafts.clear(this.intentScope());
            this.createPending.set(false);
            this.recoverableCreate.set(false);
            this.uncertain.set(false);
            this.requestId = crypto.randomUUID();
            this.commandStatus.set(
              'Opportunity request refused. Review current access, terms and existing opportunities.',
            );
          } else {
            this.uncertain.set(true);
            this.recoverableCreate.set(true);
            this.commandStatus.set(
              'Opportunity outcome unconfirmed. Resolve the saved request before another command.',
            );
          }
          if (failure.status === 401) this.session.clear();
        },
      });
  }
  createProposal(): void {
    const o = this.selected();
    if (!o || !o.canPrepareCommercial || !this.proposalReviewed || o.proposalId ||
        !exactDecimal(this.proposalFee) || !this.validCurrency(this.proposalCurrency) || this.busy() || this.uncertain()) return;
    const intent = this.currentProposalIntent(o);
    if (!this.persistProposalIntent(intent)) {
      this.commandStatus.set(
        'The proposal was not sent because this browser could not save its recovery identity.',
      );
      return;
    }
    this.savedProposalIntent = intent;
    this.proposalCreatePending.set(true);
    this.recoverableProposalCreate.set(false);
    this.sendProposalIntent(intent);
  }
  resolveSavedProposalRequest(): void {
    const intent = this.savedProposalIntent;
    const opportunity = this.selected();
    const saved = this.drafts.load(this.proposalIntentScope(), Opportunities.validProposalIntent);
    if (
      !intent ||
      !saved ||
      !opportunity ||
      !this.proposalReviewed ||
      !this.proposalCreatePending() ||
      !this.recoverableProposalCreate() ||
      this.busy() ||
      !this.sameProposalIntent(saved, intent) ||
      !this.sameProposalIntent(this.currentProposalIntent(opportunity), intent) ||
      opportunity.proposalId !== null ||
      opportunity.revision !== intent.expectedRevision
    ) {
      this.commandStatus.set(
        'The saved proposal request no longer matches current reviewed terms and opportunity state. No retry was sent.',
      );
      return;
    }
    this.sendProposalIntent(saved);
  }
  private static validProposalIntent(value: unknown): ProposalCreateIntent | null {
    if (!value || typeof value !== 'object' || Array.isArray(value)) return null;
    const v = value as Record<string, unknown>;
    const text = (key: string, max: number) =>
      typeof v[key] === 'string' && (v[key] as string).length <= max
        ? (v[key] as string)
        : null;
    const leadId = text('leadId', 36);
    const opportunityId = text('opportunityId', 36);
    const requestId = text('requestId', 36);
    const expectedRevision = text('expectedRevision', 19);
    const serviceProfile = text('serviceProfile', 100);
    const scope = text('scope', 10000);
    const exclusions = text('exclusions', 10000);
    const deliverables = text('deliverables', 10000);
    const dependencies = text('dependencies', 10000);
    // An intent stored before the timeline existed has no such key; it was created without one.
    const timeline = v['timeline'] === undefined ? '' : text('timeline', 4000);
    const fee = text('fee', 100);
    const currency = text('currency', 3);
    const periodStart = text('periodStart', 10);
    const periodEnd = text('periodEnd', 10);
    if (
      !leadId || !guidPattern.test(leadId) ||
      !opportunityId || !guidPattern.test(opportunityId) ||
      !requestId || !guidPattern.test(requestId) ||
      !expectedRevision || !/^\d{1,19}$/.test(expectedRevision) ||
      !serviceProfile || scope === null || exclusions === null || !deliverables ||
      dependencies === null || timeline === null || !fee || !exactDecimal(fee) ||
      !currency || currency.length !== 3 ||
      !periodStart || periodStart.length !== 10 ||
      !periodEnd || periodEnd.length !== 10 ||
      v['submissionPending'] !== true
    ) return null;
    return {
      leadId, opportunityId, requestId, expectedRevision, serviceProfile, scope,
      exclusions, deliverables, dependencies, timeline, fee, currency, periodStart, periodEnd,
      submissionPending: true,
    };
  }
  private proposalIntentScope(): string {
    return 'commercial-proposal-create:' + this.id;
  }
  private currentProposalIntent(opportunity: Opportunity): ProposalCreateIntent {
    return {
      leadId: this.id,
      opportunityId: opportunity.id,
      requestId: this.proposalRequestId,
      expectedRevision: opportunity.revision,
      serviceProfile: this.profile,
      scope: opportunity.entityScope,
      exclusions: this.exclusions,
      deliverables: this.deliverables,
      dependencies: this.dependencies,
      timeline: this.timeline,
      fee: this.proposalFee,
      currency: this.proposalCurrency,
      periodStart: opportunity.periodStart,
      periodEnd: opportunity.periodEnd,
      submissionPending: true,
    };
  }
  private sameProposalIntent(a: ProposalCreateIntent, b: ProposalCreateIntent): boolean {
    return a.leadId === b.leadId &&
      a.opportunityId === b.opportunityId &&
      a.requestId === b.requestId &&
      a.expectedRevision === b.expectedRevision &&
      a.serviceProfile === b.serviceProfile &&
      a.scope === b.scope &&
      a.exclusions === b.exclusions &&
      a.deliverables === b.deliverables &&
      a.dependencies === b.dependencies &&
      a.timeline === b.timeline &&
      a.fee === b.fee &&
      a.currency === b.currency &&
      a.periodStart === b.periodStart &&
      a.periodEnd === b.periodEnd &&
      a.submissionPending === b.submissionPending;
  }
  private persistProposalIntent(intent: ProposalCreateIntent): boolean {
    this.drafts.save(this.proposalIntentScope(), intent);
    const saved = this.drafts.load(this.proposalIntentScope(), Opportunities.validProposalIntent);
    return !!saved && this.sameProposalIntent(saved, intent);
  }
  private restorePendingProposalIntent(): void {
    const saved = this.drafts.load(this.proposalIntentScope(), Opportunities.validProposalIntent);
    if (!saved || saved.leadId !== this.id) return;
    this.savedProposalIntent = saved;
    this.proposalRequestId = saved.requestId;
    this.proposalCreatePending.set(true);
    this.uncertain.set(true);
    this.commandStatus.set(
      'A saved proposal request is being checked against current opportunity state.',
    );
  }
  private reconcileProposalIntent(workspace: LeadWorkspace): void {
    const intent = this.savedProposalIntent;
    if (!intent) return;
    const opportunity = workspace.opportunities.find((o) => o.id === intent.opportunityId);
    if (opportunity?.proposalId === intent.requestId) {
      this.proposalEdited = false;
      this.clearProposalIntent();
      this.uncertain.set(false);
      this.proposalReviewed = false;
      this.commandStatus.set('Persisted proposal found. Opening it.');
      void this.router.navigate(['/app/practice/proposals', intent.requestId]);
      return;
    }
    if (
      !opportunity ||
      opportunity.proposalId !== null ||
      opportunity.revision !== intent.expectedRevision
    ) {
      this.clearProposalIntent();
      this.selected.set(null);
      this.profile = this.exclusions = this.deliverables = this.dependencies = this.timeline = '';
      this.uncertain.set(false);
      this.commandStatus.set(
        'The opportunity changed while the proposal request was unresolved. No retry was sent; review the current proposal state.',
      );
      return;
    }
    this.selected.set(opportunity);
    this.profile = intent.serviceProfile;
    this.exclusions = intent.exclusions;
    this.deliverables = intent.deliverables;
    this.dependencies = intent.dependencies;
    this.timeline = intent.timeline;
    this.proposalFee = intent.fee;
    this.proposalCurrency = intent.currency;
    this.proposalCreatePending.set(true);
    this.recoverableProposalCreate.set(true);
    this.uncertain.set(true);
    this.commandStatus.set(
      'The unchanged saved proposal terms are ready. Review them and confirm before resolving the request.',
    );
  }
  private clearProposalIntent(): void {
    this.drafts.clear(this.proposalIntentScope());
    this.savedProposalIntent = null;
    this.proposalCreatePending.set(false);
    this.recoverableProposalCreate.set(false);
    this.proposalReviewed = false;
    this.proposalFee = this.proposalCurrency = '';
    this.proposalRequestId = crypto.randomUUID();
  }
  private sendProposalIntent(intent: ProposalCreateIntent): void {
    if (!this.data() || this.busy()) return;
    const fence = this.fence;
    this.busy.set(true);
    this.uncertain.set(false);
    this.commandStatus.set('Saving reviewed proposal terms…');
    this.write = this.http
      .post<unknown>('/api/ui/opportunities/' + intent.opportunityId + '/proposals', {
        requestId: intent.requestId,
        expectedRevision: intent.expectedRevision,
        serviceProfile: intent.serviceProfile,
        scope: intent.scope,
        exclusions: intent.exclusions,
        deliverables: intent.deliverables,
        dependencies: intent.dependencies,
        timeline: intent.timeline,
        fee: intent.fee,
        currency: intent.currency,
        periodStart: intent.periodStart,
        periodEnd: intent.periodEnd,
      })
      .pipe(timeout(15000))
      .subscribe({
        next: (value) => {
          if (fence !== this.fence) return;
          this.busy.set(false);
          const result = value as { id?: unknown };
          if (
            typeof result?.id !== 'string' ||
            result.id.toLowerCase() !== intent.requestId.toLowerCase()
          ) {
            this.uncertain.set(true);
            this.recoverableProposalCreate.set(true);
            this.commandStatus.set(
              'Proposal outcome unconfirmed. Resolve the saved request before another command.',
            );
            return;
          }
          this.proposalEdited = false;
          this.clearProposalIntent();
          this.uncertain.set(false);
          this.commandStatus.set('Proposal draft recorded.');
          void this.router.navigate(['/app/practice/proposals', result.id]);
        },
        error: (failure) => {
          if (fence !== this.fence) return;
          this.busy.set(false);
          if (failure.status >= 400 && failure.status < 500) {
            this.clearProposalIntent();
            this.uncertain.set(false);
            this.commandStatus.set(
              'Proposal request refused. Review current access, terms and opportunity revision.',
            );
          } else {
            this.uncertain.set(true);
            this.recoverableProposalCreate.set(true);
            this.commandStatus.set(
              'Proposal outcome unconfirmed. Resolve the saved request before another command.',
            );
          }
          if (failure.status === 401) this.session.clear();
        },
      });
  }
  load(): void {
    this.fence++;
    this.request?.unsubscribe();
    this.historyRequest?.unsubscribe();
    this.opportunitiesRequest?.unsubscribe();
    this.historyLoading.set(false);
    this.historyError.set('');
    this.opportunitiesLoading.set(false);
    this.opportunitiesError.set('');
    this.loading.set(false);
    this.data.set(null);
    this.error.set('');
    if (!guidPattern.test(this.id) || !this.session.current()?.staff) return;
    const fence = this.fence;
    this.loading.set(true);
    this.request = this.http
      .get<unknown>('/api/ui/leads/' + this.id)
      .pipe(timeout(15000))
      .subscribe({
        next: (value) => {
          if (fence !== this.fence) return;
          try {
            const v = decodeOpportunities(value);
            this.data.set(v);
            if (!this.draft.prospectiveLegalName.trim() && !this.createPending()) {
              this.draft.prospectiveLegalName = v.name.trim();
              this.refreshGeneratedScope();
            }
            const creationWasPersisted = v.opportunities.some((o) => o.id === this.requestId);
            if (
              this.uncertain() &&
              (creationWasPersisted ||
                v.opportunities.some((o) => o.id === this.selected()?.id && o.proposalId))
            ) {
              if (this.createPending() && creationWasPersisted) {
                this.drafts.clear(this.intentScope());
                this.createPending.set(false);
                this.recoverableCreate.set(false);
                this.discoveryEdited = false;
              }
              this.uncertain.set(false);
              this.proposalReviewed = false;
              this.selected.set(null);
              this.requestId = crypto.randomUUID();
              this.commandStatus.set('Persisted result found. Review current state.');
            }
            this.reconcileProposalIntent(v);
            this.reconcileUnlistedServiceIntent(v);
            this.reconcileUnlistedServiceReviewIntent(v);
          } catch {
            this.error.set('Unsupported opportunity response.');
          }
          this.loading.set(false);
        },
        error: (failure) => {
          if (fence !== this.fence) return;
          this.loading.set(false);
          this.error.set(
            'Opportunities unavailable. Current firm-wide commercial authority is required.',
          );
          if (failure.status === 401) this.session.clear();
        },
      });
  }
  loadOlderHistory(trigger?: EventTarget | null): void {
    const current = this.data();
    const oldest = current?.history[0];
    if (
      !current?.historyHasMore ||
      !oldest ||
      this.historyLoading() ||
      !guidPattern.test(this.id) ||
      !this.session.current()?.staff
    )
      return;
    const fence = this.fence;
    const focusOrigin = this.historyFocusOrigin(trigger);
    const query = `?historyBeforeOccurredAt=${encodeURIComponent(oldest.occurredAt)}&historyBeforeId=${oldest.id}`;
    this.historyLoading.set(true);
    this.historyError.set('');
    this.historyRequest = this.http
      .get<unknown>('/api/ui/leads/' + this.id + query)
      .pipe(timeout(15000))
      .subscribe({
        next: (value) => {
          if (fence !== this.fence) return;
          let finalHistoryPage = false;
          try {
            const page = decodeOpportunities(value);
            const latest = this.data();
            if (!latest || latest.id !== current.id || page.id !== latest.id || page.history.length === 0) {
              throw new Error('Lead history page does not match the current lead.');
            }
            const known = new Set(latest.history.map((event) => event.id.toLowerCase()));
            const older = page.history.filter((event) => !known.has(event.id.toLowerCase()));
            if (older.length === 0) throw new Error('Lead history page contained no earlier events.');
            const history = [...older, ...latest.history].sort((a, b) => {
              const time = Date.parse(a.occurredAt) - Date.parse(b.occurredAt);
              if (time !== 0) return time;
              const left = a.id.toLowerCase();
              const right = b.id.toLowerCase();
              return left < right ? -1 : left > right ? 1 : 0;
            });
            this.data.set({ ...latest, history, historyHasMore: page.historyHasMore });
            finalHistoryPage = !page.historyHasMore;
          } catch {
            this.historyError.set('Older lead activity could not be read safely. Refresh persisted state and retry.');
          }
          this.historyLoading.set(false);
          if (finalHistoryPage && focusOrigin) this.focusHistorySection(focusOrigin, fence);
        },
        error: (failure) => {
          if (fence !== this.fence) return;
          this.historyLoading.set(false);
          this.historyError.set('Older lead activity is unavailable. Refresh persisted state and retry.');
          if (failure.status === 401) this.session.clear();
        },
      });
  }
  private opportunityOwnerKey(): string {
    const session = this.session.current();
    return `${this.fence}:${this.id}:${session?.firmId ?? ''}:${session?.userId ?? ''}:${session?.generation ?? ''}:${session?.staff ?? false}`;
  }
  private opportunityFocusOrigin(
    trigger: EventTarget | null | undefined,
    owner: string,
  ): OpportunityFocusOrigin | null {
    const host = this.hostElement.nativeElement;
    const document = host.ownerDocument;
    if (!(trigger instanceof HTMLButtonElement) || !host.contains(trigger) ||
        (document.activeElement !== trigger && document.activeElement !== document.body)) return null;
    return { element: trigger, interaction: this.focusInteraction, owner };
  }
  private opportunityFocusIsOwned(origin: OpportunityFocusOrigin): boolean {
    const document = this.hostElement.nativeElement.ownerDocument;
    return origin.owner === this.opportunityOwnerKey() &&
      origin.interaction === this.focusInteraction &&
      (document.activeElement === origin.element || document.activeElement === document.body);
  }
  private focusLoadedOpportunities(
    origin: OpportunityFocusOrigin,
    firstNewIndex: number,
  ): void {
    afterNextRender(() => {
      if (!this.opportunityFocusIsOwned(origin)) return;
      (
        this.opportunityHeadings()[firstNewIndex]?.nativeElement ??
        this.opportunitiesSection()?.nativeElement
      )?.focus();
    }, { injector: this.renderInjector });
  }
  private restoreOpportunityRetryFocus(origin: OpportunityFocusOrigin): void {
    afterNextRender(() => {
      if (
        !this.opportunityFocusIsOwned(origin) ||
        !origin.element.isConnected ||
        !this.hostElement.nativeElement.contains(origin.element) ||
        origin.element.disabled
      ) return;
      origin.element.focus();
    }, { injector: this.renderInjector });
  }
  loadOlderOpportunities(trigger?: EventTarget | null): void {
    const current = this.data();
    const oldest = current?.opportunities.at(-1);
    if (
      !current?.opportunitiesHasMore ||
      !oldest ||
      this.opportunitiesLoading() ||
      this.loading() ||
      !guidPattern.test(this.id) ||
      !this.session.current()?.staff
    )
      return;
    const owner = this.opportunityOwnerKey();
    const focusOrigin = this.opportunityFocusOrigin(trigger, owner);
    const firstNewIndex = current.opportunities.length;
    const query = `?opportunityBeforeCreatedAt=${encodeURIComponent(oldest.createdAt)}&opportunityBeforeId=${oldest.id}`;
    this.opportunitiesLoading.set(true);
    this.opportunitiesError.set('');
    this.opportunitiesRequest = this.http
      .get<unknown>('/api/ui/leads/' + this.id + query)
      .pipe(timeout(15000))
      .subscribe({
        next: (value) => {
          if (owner !== this.opportunityOwnerKey()) return;
          let opportunityPageLoaded = false;
          let retryPagerAfterDecodeFailure = false;
          try {
            const page = decodeOpportunities(value);
            const latest = this.data();
            if (
              !latest ||
              latest.id !== current.id ||
              page.id !== latest.id ||
              (page.opportunities.length === 0 && page.opportunitiesHasMore)
            )
              throw new Error('Lead opportunity page does not match the current lead.');
            const known = new Set(latest.opportunities.map((opportunity) => opportunity.id.toLowerCase()));
            const older = page.opportunities.filter((opportunity) => {
              const key = opportunity.id.toLowerCase();
              if (known.has(key)) return false;
              known.add(key);
              return true;
            });
            if (older.length === 0 && page.opportunitiesHasMore)
              throw new Error('Lead opportunity page did not advance.');
            this.data.set({
              ...latest,
              opportunities: [...latest.opportunities, ...older],
              opportunitiesHasMore: page.opportunitiesHasMore,
            });
            opportunityPageLoaded = true;
          } catch {
            this.opportunitiesError.set('Older opportunities could not be read safely. Refresh persisted state and retry.');
            retryPagerAfterDecodeFailure = true;
          }
          this.opportunitiesLoading.set(false);
          if (opportunityPageLoaded && focusOrigin)
            this.focusLoadedOpportunities(focusOrigin, firstNewIndex);
          else if (retryPagerAfterDecodeFailure && focusOrigin)
            this.restoreOpportunityRetryFocus(focusOrigin);
        },
        error: (failure) => {
          if (owner !== this.opportunityOwnerKey()) return;
          this.opportunitiesLoading.set(false);
          if (failure.status === 401 || failure.status === 403) {
            this.reset();
            this.error.set('Opportunities unavailable. Current firm-wide commercial authority is required.');
            if (failure.status === 401) this.session.clear();
            return;
          }
          this.opportunitiesError.set('Older opportunities are unavailable. Refresh persisted state and retry.');
          if (focusOrigin) this.restoreOpportunityRetryFocus(focusOrigin);
        },
      });
  }
}
