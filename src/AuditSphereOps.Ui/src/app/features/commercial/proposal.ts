import { CodeLabelPipe, MoneyPipe, StatusChip, UtcTimePipe } from '../../core/ui';
import { Component, DestroyRef, ElementRef, HostListener, Injector, afterNextRender, effect, inject, signal, untracked, viewChild } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatDialog } from '@angular/material/dialog';
import { UnsavedChangesDialog } from '../../core/unsaved-changes';
import { CommercialFormDraft, textFields } from './commercial-form-draft';
import { firstValueFrom, Subscription, timeout } from 'rxjs';
import { SessionService } from '../../core/session';
import { Drafts } from '../../core/drafts';
import { Quotation } from './quotation';
import { CommercialDocuments } from './documents';
import { FeeAgreement } from './fee-agreement';
import { exactDecimal, guidPattern } from '../../core/contracts';
const proposalSections = ['Overview', 'Quotation', 'Documents', 'Billing', 'Workflow', 'History'] as const;
type ProposalSection = (typeof proposalSections)[number];

export function proposalSection(value: string | null): ProposalSection {
  return proposalSections.find(section => section.toLowerCase() === value) ?? 'Overview';
}

/** Display minor units where possible without rounding away material precision. */
export function proposalFeePlaces(value: string): number {
  const fraction = value.split('.')[1]?.replace(/0+$/, '') ?? '';
  return Math.max(2, fraction.length);
}

interface History {
  id: string;
  revision: string;
  status: string;
  fee: string;
  currency: string;
  createdAt: string;
  sentAt: string | null;
  responseAt: string | null;
}
interface ProposalDispatchPreview {
  purpose: 'COMMERCIAL';
  resolutionStatus: 'RESOLVED' | 'NO_RECIPIENT' | 'AMBIGUOUS' | 'OVERRIDDEN' | 'DENIED' | 'INVALID_RECIPIENT' | 'UNAVAILABLE';
  recipientName: string | null;
  recipientEmail: string | null;
  authorityBasis: string | null;
  resolvedAsOf: string;
  quotationStatus: string;
  quotationValidUntil: string | null;
  artifactStatus: string;
  offerSha256: string | null;
  canQueue: boolean;
  message: string | null;
}
interface Proposal {
  id: string;
  opportunityId: string;
  leadName: string;
  serviceRoute: string;
  entityScope: string;
  stage: string;
  revision: string;
  status: string;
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
  responseReason: string | null;
  clientId: string | null;
  canApprove: boolean;
  ownerName: string;
  authorName: string;
  reviewerName: string;
  approvedAt: string | null;
  sentAt: string | null;
  responseAt: string | null;
  supersedesId: string | null;
  sentOfferSha256: string | null;
  dispatchState: string | null;
  dispatchedAt: string | null;
  dispatchRecipient: string | null;
  responseOfferSha256: string | null;
  respondentName: string | null;
  respondentEmail: string | null;
  responseChannel: string | null;
  responseEvidenceReference: string | null;
  responseAuthorityBasis: string | null;
  responseRecordedByName: string | null;
  dispatchPreview: ProposalDispatchPreview;
  versions: History[];
}
interface ProposalRevisionIntent {
  proposalId: string;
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
export function decodeProposal(value: unknown): Proposal {
  if (!value || typeof value !== 'object') throw new Error('Invalid proposal');
  const v = value as Record<string, unknown>;
  if (
    !['id', 'opportunityId'].every(
      (k) => typeof v[k] === 'string' && guidPattern.test(v[k] as string),
    ) ||
    ![
      'leadName',
      'serviceRoute',
      'entityScope',
      'stage',
      'revision',
      'status',
      'serviceProfile',
      'scope',
      'exclusions',
      'deliverables',
      'dependencies',
      'timeline',
      'currency',
      'periodStart',
      'periodEnd',
    ].every((k) => typeof v[k] === 'string') ||
    !/^\d{1,19}$/.test(v['revision'] as string) ||
    !exactDecimal(v['fee']) ||
    typeof v['canApprove'] !== 'boolean' ||
    !['ownerName', 'authorName', 'reviewerName'].every((k) => typeof v[k] === 'string') ||
    !['approvedAt', 'sentAt', 'responseAt', 'supersedesId', 'dispatchedAt'].every(
      (k) => v[k] === null || typeof v[k] === 'string',
    ) ||
    (v['supersedesId'] !== null &&
      (typeof v['supersedesId'] !== 'string' || !guidPattern.test(v['supersedesId'] as string))) ||
    (v['clientId'] !== null &&
      (typeof v['clientId'] !== 'string' || !guidPattern.test(v['clientId']))) ||
    (v['responseReason'] !== null && typeof v['responseReason'] !== 'string') ||
    ![
      'sentOfferSha256',
      'dispatchState',
      'dispatchRecipient',
      'responseOfferSha256',
      'respondentName',
      'respondentEmail',
      'responseEvidenceReference',
      'responseAuthorityBasis',
      'responseRecordedByName',
    ].every((k) => v[k] === null || typeof v[k] === 'string') ||
    // Null on responses recorded before channels were captured; any other value must be an approved channel.
    (v['responseChannel'] !== null && (typeof v['responseChannel'] !== 'string' || !isResponseChannel(v['responseChannel']))) ||
    !Array.isArray(v['versions']) ||
    v['versions'].length > 100
  )
    throw new Error('Invalid proposal');
  for (const h of v['versions'])
    if (
      !h ||
      typeof h.id !== 'string' ||
      !guidPattern.test(h.id) ||
      typeof h.revision !== 'string' ||
      !/^\d{1,19}$/.test(h.revision) ||
      !exactDecimal(h.fee) ||
      !['status', 'currency', 'createdAt'].every((k) => typeof h[k] === 'string') ||
      !['sentAt', 'responseAt'].every((k) => h[k] === null || typeof h[k] === 'string')
    )
      throw new Error('Invalid version');
  const preview = v['dispatchPreview'];
  if (!preview || typeof preview !== 'object' || Array.isArray(preview))
    throw new Error('Invalid proposal dispatch preview');
  const dispatch = preview as Record<string, unknown>;
  if (
    dispatch['purpose'] !== 'COMMERCIAL' ||
    !['RESOLVED', 'NO_RECIPIENT', 'AMBIGUOUS', 'OVERRIDDEN', 'DENIED', 'INVALID_RECIPIENT', 'UNAVAILABLE']
      .includes(String(dispatch['resolutionStatus'])) ||
    !['recipientName', 'recipientEmail', 'authorityBasis', 'quotationValidUntil', 'offerSha256', 'message']
      .every((k) => dispatch[k] === null || typeof dispatch[k] === 'string') ||
    typeof dispatch['resolvedAsOf'] !== 'string' || !/^\d{4}-\d{2}-\d{2}$/.test(dispatch['resolvedAsOf']) ||
    !['MISSING', 'NOT_APPROVED', 'EXPIRED', 'APPROVAL_REVOKED', 'NO_EXPIRY', 'CURRENT']
      .includes(String(dispatch['quotationStatus'])) ||
    (dispatch['quotationValidUntil'] !== null &&
      (typeof dispatch['quotationValidUntil'] !== 'string' || !Number.isFinite(Date.parse(dispatch['quotationValidUntil'])))) ||
    !['NOT_GENERATED', 'STALE_QUOTATION', 'INVALID_DIGEST', 'CURRENT'].includes(String(dispatch['artifactStatus'])) ||
    (dispatch['offerSha256'] !== null &&
      (typeof dispatch['offerSha256'] !== 'string' || !/^[0-9a-f]{64}$/i.test(dispatch['offerSha256']))) ||
    typeof dispatch['canQueue'] !== 'boolean'
  )
    throw new Error('Invalid proposal dispatch preview');
  return v as unknown as Proposal;
}
/** How the client's response reached the firm (STE v2.2 section 4.1.3). The server stores and validates the same values. */
export const RESPONSE_CHANNELS = [
  { value: 'EMAIL', label: 'Email' },
  { value: 'SIGNED_LETTER', label: 'Signed letter' },
  { value: 'IN_PERSON', label: 'In person' },
  { value: 'PHONE', label: 'Phone' },
] as const;

export function isResponseChannel(value: string): boolean {
  return RESPONSE_CHANNELS.some((channel) => channel.value === value);
}

@Component({
  selector: 'audit-proposal',
  styleUrl: './proposal.scss',
  imports: [
    CodeLabelPipe,
    MoneyPipe,
    StatusChip,
    UtcTimePipe,
    FeeAgreement,
    CommercialDocuments,
    Quotation,
    RouterLink,
    FormsModule,
    MatButtonModule,
    MatProgressBarModule,
  ],
  template: `
    <nav aria-label="Breadcrumb" class="breadcrumb">
      <a routerLink="/app/practice/leads">Leads</a><span aria-hidden="true"> / </span>
      <a routerLink="/app/practice/pipeline">Opportunity pipeline</a>
      <span aria-hidden="true"> / </span><span aria-current="page">Proposal</span>
    </nav>
    <header class="proposal-header">
      <h1>Proposal</h1>
      @if (data(); as proposal) {
        <h2 class="proposal-client">{{ proposal.leadName }}</h2>
        <p class="proposal-state" [attr.data-status]="proposal.status"><audit-status [value]="proposal.status" /> <span>Revision {{ proposal.revision }}</span></p>
      }
    </header>
    @if (loading()) {
      <mat-progress-bar mode="indeterminate" aria-label="Loading proposal" />
    }
    @if (error()) {
      <p role="alert">{{ error() }}</p>
      <button matButton (click)="load()">Retry</button>
    }
    @if (data(); as proposal) {
      <nav class="proposal-sections" aria-label="Proposal sections">
        @for (section of sections; track section) {
          <button matButton type="button" [id]="'proposal-select-' + section"
            [attr.aria-pressed]="activeSection() === section"
            [attr.aria-controls]="panelId(section)" (click)="navigateSection(section)">{{ section }}</button>
        }
      </nav>
      @if (revisionCreatePending() || uncertain() || quotationEditor()?.uncertain() ||
           documentEditor()?.uncertain() || feeEditor()?.uncertain()) {
        <aside class="proposal-card" aria-label="Unconfirmed outcomes">
          <p role="status">Check persisted results before retrying an unconfirmed action.</p>
          @if (revisionCreatePending() || uncertain()) {
            <button matButton (click)="openWorkflow(true)">Proposal recovery</button>
          }
          @if (quotationEditor()?.uncertain()) { <button matButton (click)="openSection('Quotation')">Quotation recovery</button> }
          @if (documentEditor()?.uncertain()) { <button matButton (click)="openSection('Documents')">Document recovery</button> }
          @if (feeEditor()?.uncertain()) { <button matButton (click)="openSection('Billing')">Billing recovery</button> }
        </aside>
      }
      <section id="proposal-overview-heading" aria-labelledby="proposal-select-Overview" [hidden]="activeSection() !== 'Overview'">
        <div class="proposal-overview">
          <article class="proposal-card">
            <h2 tabindex="-1">Proposal summary</h2>
            <p class="proposal-fee">{{ proposal.currency }} {{ proposal.fee | money:feePlaces(proposal.fee) }}</p>
            <dl class="proposal-facts">
              <div><dt>Reporting period</dt><dd>{{ proposal.periodStart }} to {{ proposal.periodEnd }}</dd></div>
              <div><dt>Service</dt><dd>{{ proposal.serviceRoute | codeLabel }} · {{ proposal.serviceProfile }}</dd></div>
              <div><dt>Commercial owner</dt><dd>{{ proposal.ownerName }}</dd></div>
              <div><dt>Timeline</dt><dd>{{ proposal.timeline || 'Not offered' }}</dd></div>
            </dl>
          </article>
          <aside class="proposal-card">
            <h2>Current action</h2>
            @switch (proposal.status) {
              @case ('DRAFT') {
                @if (proposal.canApprove) {
                  <p>Review the current proposal before recording independent approval.</p>
                  <button matButton="filled" (click)="openWorkflow()">Review proposal</button>
                } @else {
                  <p>An independent commercial reviewer is needed before this proposal can proceed.</p>
                  <button matButton="filled" (click)="openSection('Quotation')">Check quotation readiness</button>
                }
              }
              @case ('INTERNAL_REVIEW') {
                @if (loading() || dispatchBasisPending()) {
                  <p>The dispatch basis is being checked. Review persisted results before queuing the offer.</p>
                  <button matButton="filled" (click)="openWorkflow()">Inspect dispatch</button>
                } @else if (proposal.dispatchPreview.canQueue) {
                  <p>Check the resolved recipient and exact rendered offer before queuing it.</p>
                  <button matButton="filled" (click)="openWorkflow()">Review offer for dispatch</button>
                } @else if (proposal.dispatchPreview.resolutionStatus === 'RESOLVED' &&
                            ['MISSING', 'NOT_APPROVED', 'EXPIRED', 'APPROVAL_REVOKED'].includes(proposal.dispatchPreview.quotationStatus)) {
                  <p>The quotation needs attention before dispatch.</p>
                  <button matButton="filled" (click)="openSection('Quotation')">Check quotation readiness</button>
                } @else if (proposal.dispatchPreview.resolutionStatus === 'RESOLVED' &&
                            proposal.dispatchPreview.artifactStatus !== 'CURRENT') {
                  <p>Check the rendered brief quotation before dispatch.</p>
                  <button matButton="filled" (click)="openSection('Documents')">Check offer document</button>
                } @else {
                  <p>Review the recorded dispatch conditions before taking further action.</p>
                  <button matButton="filled" (click)="openWorkflow()">Inspect dispatch blockers</button>
                }
              }
              @case ('SENT') {
                @if (proposal.sentOfferSha256) {
                  <p>Record the client’s response against the exact dispatched offer.</p>
                  <button matButton="filled" (click)="openWorkflow()">Review client response</button>
                } @else {
                  <p>The exact dispatched offer is unavailable. Check the recorded dispatch evidence.</p>
                  <button matButton="filled" (click)="openWorkflow()">Inspect dispatch evidence</button>
                }
              }
              @case ('ACCEPTED') {
                <p>Commercial acceptance is recorded.</p>
                @if (proposal.clientId) {
                  <a matButton="filled" [routerLink]="['/app/clients', proposal.clientId]">Open client</a>
                } @else {
                  <a matButton="filled" [routerLink]="['/app/practice/proposals', id, 'client-conversion']">Review client conversion</a>
                }
              }
              @default {
                <p>Inspect the recorded terms and revisions.</p>
                <button matButton="filled" (click)="openSection('History')">Review proposal history</button>
              }
            }
          </aside>
          <article class="proposal-card">
            <h2>Proposal terms</h2>
            <dl class="proposal-terms">
              <dt>Scope</dt><dd>{{ proposal.scope }}</dd>
              <dt>Exclusions</dt><dd>{{ proposal.exclusions }}</dd>
              <dt>Deliverables</dt><dd>{{ proposal.deliverables }}</dd>
              <dt>Dependencies</dt><dd>{{ proposal.dependencies }}</dd>
            </dl>
          </article>
        </div>
        <details class="proposal-card"><summary>Technical details / evidence</summary>
      <dl>
        <dt>Proposal ID</dt>
        <dd>
          <code>{{ proposal.id }}</code>
        </dd>
        <dt>Service</dt>
        <dd>{{ proposal.serviceRoute }} · {{ proposal.serviceProfile }}</dd>
        <dt>Entity scope</dt>
        <dd>{{ proposal.entityScope }}</dd>
        <dt>Opportunity stage</dt>
        <dd>{{ proposal.stage }}</dd>
        <dt>Period</dt>
        <dd>{{ proposal.periodStart }} to {{ proposal.periodEnd }}</dd>
        <dt>Fee</dt>
        <dd>{{ proposal.fee }} {{ proposal.currency }}</dd>
        <dt>Commercial owner</dt>
        <dd>{{ proposal.ownerName }}</dd>
        <dt>Proposal author</dt>
        <dd>{{ proposal.authorName }}</dd>
        <dt>Internal review</dt>
        <dd>
          {{ proposal.reviewerName
          }}{{
            proposal.approvedAt
              ? ' · ' + proposal.approvedAt
              : ' · Not recorded'
          }}
        </dd>
        <dt>Delivery</dt>
        <dd>
          {{
            proposal.sentAt
              ? 'Recorded sent ' + proposal.sentAt
              : 'Not recorded as sent'
          }}
        </dd>
        <dt>Client response</dt>
        <dd>
          {{
            proposal.responseAt
              ? proposal.status +
                ' · ' +
                proposal.responseAt
              : 'Not recorded'
          }}
        </dd>
        @if (proposal.dispatchState) {
          <dt>Email dispatch</dt>
          <dd>
            @switch (proposal.dispatchState) {
              @case ('QUEUED') {
                Email queued for {{ proposal.dispatchRecipient ?? 'the recorded recipient' }}; awaiting the isolated mail worker.
              }
              @case ('DISPATCHED') {
                The send to {{ proposal.dispatchRecipient ?? 'the recorded recipient' }} is in flight with the isolated mail worker.
              }
              @case ('PROVIDER_ACCEPTED') {
                The mail provider accepted the send to {{ proposal.dispatchRecipient ?? 'the recorded recipient' }}
                @if (proposal.dispatchedAt) { at {{ proposal.dispatchedAt | utcTime }} }. Delivery confirmation is separate evidence.
              }
              @case ('DELIVERED') {
                Delivery is recorded for {{ proposal.dispatchRecipient ?? 'the recorded recipient' }}
                @if (proposal.dispatchedAt) { at {{ proposal.dispatchedAt | utcTime }} }.
              }
              @case ('REJECTED') {
                The mail provider refused the send to {{ proposal.dispatchRecipient ?? 'the recorded recipient' }}. Reconcile the dispatch before relying on receipt.
              }
              @case ('UNKNOWN') {
                The send outcome is unknown. Reconcile the original mail operation.
              }
              @default { Recorded dispatch state: {{ proposal.dispatchState | codeLabel }}. }
            }
          </dd>
        }
        @if (proposal.sentOfferSha256) {
          <dt>Offer identity</dt>
          <dd>
            <code>{{ proposal.sentOfferSha256 }}</code>
          </dd>
        }
        @if (proposal.respondentName) {
          <dt>Respondent</dt>
          <dd>
            {{
              proposal.respondentName +
                (proposal.respondentEmail ? ' <' + proposal.respondentEmail + '>' : '') +
                (proposal.responseEvidenceReference ? ' · evidence: ' + proposal.responseEvidenceReference : '')
            }}
          </dd>
        }
        @if (proposal.responseChannel) {
          <dt>Response channel</dt>
          <dd>{{ channelLabel(proposal.responseChannel) }}</dd>
        }
        @if (proposal.status === 'ACCEPTED' || proposal.status === 'DECLINED') {
          <dt>Response provenance</dt>
          <dd>
            {{ proposal.responseRecordedByName
              ? 'Recorded by ' + proposal.responseRecordedByName + ' · ' + authorityBasisLabel(proposal.responseAuthorityBasis)
              : 'Legacy response · recorder and authority basis were not captured' }}
          </dd>
        }
        @if (proposal.supersedesId) {
          <dt>Supersedes</dt>
          <dd>
            <code>{{ proposal.supersedesId }}</code>
          </dd>
        }
        <dt>Response note</dt>
        <dd>{{ proposal.responseReason ?? 'Not recorded' }}</dd>
      </dl>
        </details>
      </section>
      <section id="proposal-panel-Quotation" class="proposal-card" aria-labelledby="proposal-select-Quotation" [hidden]="activeSection() !== 'Quotation'">
        @if (opened().has('Quotation')) { <audit-quotation [proposalId]="proposal.id" (changed)="quotationChanged()" /> }
      </section>
      <section id="proposal-panel-Documents" class="proposal-card" aria-labelledby="proposal-select-Documents" [hidden]="activeSection() !== 'Documents'">
        @if (opened().has('Documents')) { <audit-commercial-documents [proposalId]="proposal.id" [basisNeedsReview]="refreshDocuments() || quotationOutcomePending()"
            (changed)="documentChanged($event)" /> }
      </section>
      <section id="proposal-fee-agreement" class="proposal-card" aria-labelledby="proposal-select-Billing" [hidden]="activeSection() !== 'Billing'">
        @if (opened().has('Billing')) { <audit-fee-agreement [proposalId]="proposal.id" [basisNeedsReview]="refreshBilling() || billingBasisPending()" /> }
      </section>
      <section id="proposal-workflow-heading" class="proposal-card" aria-labelledby="proposal-select-Workflow" [hidden]="activeSection() !== 'Workflow'">
      @if (proposal.status === 'INTERNAL_REVIEW') {
        @if (loading() || dispatchBasisPending()) {
          <p role="status">The earlier dispatch preview is not current while the offer basis is being checked.</p>
        }
        <section aria-label="Proposal dispatch preview" [hidden]="loading() || dispatchBasisPending()">
          <h2 id="proposal-dispatch-heading" tabindex="-1">Dispatch preview</h2>
          <p>Purpose: {{ proposal.dispatchPreview.purpose }} · Resolved for {{ proposal.dispatchPreview.resolvedAsOf }}</p>
          <dl>
            <dt>Recipient resolution</dt>
            <dd>{{ proposal.dispatchPreview.resolutionStatus }}</dd>
            <dt>Recipient</dt>
            <dd>{{ proposal.dispatchPreview.recipientName ?? 'Not resolved' }}
              @if (proposal.dispatchPreview.recipientEmail) { &lt;{{ proposal.dispatchPreview.recipientEmail }}&gt; }
            </dd>
            <dt>Authority basis</dt>
            <dd>{{ previewBasisLabel(proposal.dispatchPreview.authorityBasis) }}</dd>
            <dt>Quotation expiry</dt>
            <dd>{{ proposal.dispatchPreview.quotationValidUntil
              ? formatUtc(proposal.dispatchPreview.quotationValidUntil)
              : proposal.dispatchPreview.quotationStatus === 'NO_EXPIRY' ? 'No expiry recorded' : proposal.dispatchPreview.quotationStatus }}</dd>
            <dt>Rendered offer</dt>
            <dd>{{ proposal.dispatchPreview.artifactStatus }}</dd>
            @if (proposal.dispatchPreview.offerSha256) {
              <dt>Offer identity</dt><dd><code>{{ proposal.dispatchPreview.offerSha256 }}</code></dd>
            }
          </dl>
          @if (proposal.dispatchPreview.message) { <p>{{ proposal.dispatchPreview.message }}</p> }
          <p>This is a read-only preview. The server rechecks the recipient, quotation and artifact at dispatch.</p>
          <button matButton [disabled]="busy()" (click)="load()">Refresh dispatch preview</button>
        </section>
      }
      <h2>Commercial workflow</h2>
      <p>
        Sending queues exactly one durable email bound to the exact dispatched offer identity; its
        delivery state is tracked by the mail worker below. A commercial acceptance does not activate
        professional work.
      </p>
      <label [hidden]="revisionOpen() || revisionCreatePending()"
        ><input type="checkbox" [(ngModel)]="reviewed" [disabled]="busy()" /> I reviewed this
        revision and confirm the selected commercial action.</label
      >
      @if (proposal.status === 'DRAFT') {
        @if (proposal.canApprove) {
          <button
            matButton
            [disabled]="!reviewed || busy() || uncertain() || revisionOpen()"
            (click)="action('review')"
          >
            Submit for independent internal review
          </button>
        } @else {
          <p>An independent commercial reviewer must review your proposal.</p>
        }
      }
      @if (proposal.status === 'INTERNAL_REVIEW') {
        <button matButton [disabled]="!reviewed || busy() || uncertain() || revisionOpen() || loading() || dispatchBasisPending() || !proposal.dispatchPreview.canQueue" (click)="action('sent')">
          Queue offer for sending
        </button>
      }
      @if (proposal.dispatchState) {
        <dl class="kv">
          <dt>Offer dispatch</dt>
          <dd>
            {{
              proposal.dispatchState === 'PROVIDER_ACCEPTED' || proposal.dispatchState === 'DELIVERED'
                ? 'The mail provider accepted the send to ' +
                  (proposal.dispatchRecipient ?? 'the recorded recipient') +
                  ' at ' +
                  (proposal.dispatchedAt ?? 'an unrecorded time').slice(0, 16).replace('T', ' ') +
                  ' UTC; delivery confirmation is separate evidence.'
                : proposal.dispatchState === 'REJECTED'
                  ? 'The mail provider refused the send to ' +
                    (proposal.dispatchRecipient ?? 'the recorded recipient') +
                    '; recover the dispatch before relying on client receipt.'
                  : proposal.dispatchState === 'UNKNOWN'
                    ? 'The send outcome for ' +
                      (proposal.dispatchRecipient ?? 'the recorded recipient') +
                      ' is unknown; reconcile the mail operation before relying on client receipt.'
                    : proposal.dispatchState === 'DISPATCHED'
                      ? 'The send to ' + (proposal.dispatchRecipient ?? 'the recorded recipient') +
                        ' is in flight with the isolated mail worker.'
                      : 'Email queued for ' + (proposal.dispatchRecipient ?? 'the recorded recipient') +
                        '; awaiting the isolated mail worker.'
            }}
          </dd>
          <dt>Dispatched offer identity</dt>
          <dd><code>{{ proposal.sentOfferSha256 ?? 'Not recorded' }}</code></dd>
        </dl>
      }
      @if (proposal.status === 'SENT') {
        <p>
          Fee under review: {{ proposal.fee }} {{ proposal.currency }} · revision
          {{ proposal.revision }}. Record the response against the dispatched offer identity
          shown above; a superseded or revised offer cannot be accepted.
        </p>
        <label
          >Respondent name<input
            type="text"
            [(ngModel)]="respondentName"
            (ngModelChange)="reviewed = false"
            maxlength="200"
            [disabled]="busy()"
            name="respondentName"
        /></label>
        <label
          >Respondent email<input
            type="email"
            [(ngModel)]="respondentEmail"
            (ngModelChange)="reviewed = false"
            maxlength="320"
            [disabled]="busy()"
            name="respondentEmail"
        /></label>
        <label for="responseChannel">Response channel</label>
        <select
          id="responseChannel"
          aria-label="Response channel"
          [(ngModel)]="responseChannel"
          (ngModelChange)="reviewed = false"
          [disabled]="busy()"
          name="responseChannel"
        >
          <option value="" disabled>Choose how the response arrived</option>
          @for (channel of responseChannels; track channel.value) {
            <option [value]="channel.value">{{ channel.label }}</option>
          }
        </select>
        <label
          >Evidence reference<input
            type="text"
            [(ngModel)]="evidenceReference"
            (ngModelChange)="reviewed = false"
            maxlength="300"
            [disabled]="busy()"
            name="evidenceReference"
            placeholder="e.g. signed acceptance letter received 2026-10-07"
        /></label>
        <label
          >Client response reason<textarea
            [(ngModel)]="reason"
            (ngModelChange)="reviewed = false"
            maxlength="1000"
            [disabled]="busy()"
            name="responseReason"
          ></textarea>
        </label>
        <button
          matButton
          [disabled]="
            !reviewed || busy() || uncertain() || revisionOpen() || !proposal.sentOfferSha256 || !respondentName.trim() || !respondentEmail.trim() || !responseChannel || !evidenceReference.trim()
          "
          (click)="recordResponse('ACCEPTED')"
        >
          Record client acceptance
        </button>
        <button
          matButton
          [disabled]="!reviewed || busy() || uncertain() || revisionOpen() || !reason.trim() || !respondentName.trim() || !respondentEmail.trim() || !proposal.sentOfferSha256"
          (click)="recordResponse('DECLINED')"
        >
          Record client decline
        </button>
      }
      @if (proposal.status === 'ACCEPTED' && !proposal.clientId) {
        <a [routerLink]="['/app/practice/proposals', id, 'client-conversion']"
          >Review prospect-to-client conversion</a
        >
      }
      @if (proposal.clientId) {
        <a [routerLink]="['/app/clients', proposal.clientId]"
          >Open client for professional acceptance</a
        >
      }
      @if (
        proposal.stage !== 'WON' &&
        proposal.stage !== 'LOST' &&
        proposal.status !== 'ACCEPTED' &&
        !proposal.clientId
      ) {
        <details class="revision-editor" [open]="revisionOpen() || revisionCreatePending()" (toggle)="revisionDisclosureChanged($any($event.target).open)">
        <summary>Create a revised proposal</summary>
        <p>
          This creates a new draft and supersedes the current revision. Independent review is
          required again.
        </p>
        <form (ngSubmit)="revise()">
          <h3>Service and reporting period</h3>
          <label
            >Service profile<input
              name="profile"
              [(ngModel)]="draft.serviceProfile"
              (ngModelChange)="reviewed = false"
              [disabled]="busy() || revisionCreatePending()"
              required
              maxlength="100"
          /></label>
          <label
            >Period start<input
              name="start"
              type="date"
              [(ngModel)]="draft.periodStart"
              (ngModelChange)="reviewed = false"
              [disabled]="busy() || revisionCreatePending()"
              required
          /></label>
          <label
            >Period end<input
              name="end"
              type="date"
              [(ngModel)]="draft.periodEnd"
              (ngModelChange)="reviewed = false"
              [disabled]="busy() || revisionCreatePending()"
              required
          /></label>
          <h3>Scope and delivery terms</h3>
          <label
            >Scope<textarea
              name="scope"
              [(ngModel)]="draft.scope"
              (ngModelChange)="reviewed = false"
              [disabled]="busy() || revisionCreatePending()"
              required
              maxlength="10000"
            ></textarea>
          </label>
          <label
            >Exclusions<textarea
              name="exclusions"
              [(ngModel)]="draft.exclusions"
              (ngModelChange)="reviewed = false"
              [disabled]="busy() || revisionCreatePending()"
              maxlength="10000"
            ></textarea>
          </label>
          <label
            >Deliverables<textarea
              name="deliverables"
              [(ngModel)]="draft.deliverables"
              (ngModelChange)="reviewed = false"
              [disabled]="busy() || revisionCreatePending()"
              required
              maxlength="10000"
            ></textarea>
          </label>
          <label
            >Dependencies<textarea
              name="dependencies"
              [(ngModel)]="draft.dependencies"
              (ngModelChange)="reviewed = false"
              [disabled]="busy() || revisionCreatePending()"
              maxlength="10000"
            ></textarea>
          </label>
          <label
            >Estimated execution timeline (required for a new quotation)<textarea
              name="timeline"
              [(ngModel)]="draft.timeline"
              (ngModelChange)="reviewed = false"
              [disabled]="busy() || revisionCreatePending()"
              maxlength="4000"
            ></textarea>
            <small>A draft may omit this; generating a new brief quotation requires it. A changed offered timeline is a new revision and needs fresh acceptance.</small>
          </label>
          <h3>Commercial fee</h3>
          <label
            >Fee<input
              name="fee"
              [(ngModel)]="draft.fee"
              (ngModelChange)="reviewed = false"
              [disabled]="busy() || revisionCreatePending()"
              inputmode="decimal"
              required
          /></label>
          <label
            >Currency<input
              name="currency"
              [(ngModel)]="draft.currency"
              (ngModelChange)="reviewed = false"
              [disabled]="busy() || revisionCreatePending()"
              required
              maxlength="3"
          /></label>
          <label class="revision-review">
            <input type="checkbox" name="revisionReviewed" [(ngModel)]="reviewed" [disabled]="busy()" />
            I reviewed the revised terms and confirm this new revision.
          </label>
          <button matButton type="submit" [disabled]="!reviewed || busy() || uncertain()">
            Create reviewed revision
          </button>
        </form>
        @if (revisionCreatePending()) {
          <section aria-label="Proposal revision recovery">
            <p role="alert">
              A saved proposal revision may have completed. Check persisted revisions before retrying.
            </p>
            @if (recoverableRevisionCreate()) {
              <p>
                No matching revision was found and the proposal is unchanged. Review the saved terms
                again before retrying with the same request identity.
              </p>
              <button
                matButton
                [disabled]="!reviewed || busy()"
                (click)="resolveSavedRevisionRequest()"
              >
                Retry saved proposal revision
              </button>
            } @else {
              <button
                matButton
                [disabled]="busy() || loading()"
                (click)="checkSavedRevisionRequest()"
              >
                Check saved proposal revision
              </button>
            }
          </section>
        }
      <p>
        Tab drafts retain only unsubmitted fields, never assent. Recovery requires this current
        proposal revision and session.
      </p>
      <button
        matButton
        [disabled]="busy() || uncertain() || !tabDraft.scope()"
        (click)="saveTabDraft()"
      >
        Save proposal tab draft
      </button>
      <button
        matButton
        [disabled]="busy() || uncertain() || !tabDraft.scope()"
        (click)="recoverTabDraft()"
      >
        Recover proposal tab draft
      </button>
        </details>
      }
      </section>
      <section id="proposal-revisions-heading" class="proposal-card" aria-labelledby="proposal-select-History" [hidden]="activeSection() !== 'History'">
      <h2>Recorded revisions</h2>
      @if (!proposal.versions.length) { <p>Recorded proposal revisions will appear here as they are saved.</p> }
      @if (proposal.versions.length > 1 || (proposal.versions.length === 1 && proposal.versions[0].id !== proposal.id)) {
      <label>Compare recorded revision
        <select aria-label="Compare recorded revision" [value]="comparisonRevisionId()"
          (change)="compareRevision($any($event.target).value)" [disabled]="loading()">
          <option value="">Choose a revision to compare</option>
          @for (version of proposal.versions; track version.id) {
            @if (version.id !== proposal.id) { <option [value]="version.id">Revision {{ version.revision }} · {{ version.status }}</option> }
          }
        </select>
      </label>
      } @else {
        <p>No other recorded revision is available to compare.</p>
      }
      @if (comparisonLoading()) { <p role="status">Loading the selected authorized revision…</p> }
      @if (comparisonMessage()) { <p role="status">{{ comparisonMessage() }}</p> }
      @if (comparison(); as compared) {
        <p>Read-only comparison. Each offer retains its own acceptance and exact response evidence.</p>
        <div class="table-scroll" tabindex="0" role="region" aria-label="Proposal revision comparison"><table class="revision-comparison">
          <caption>Proposal revision {{ proposal.revision }} compared with selected revision {{ compared.revision }}</caption>
          <thead><tr><th scope="col">Field</th><th scope="col">Revision {{ proposal.revision }}</th><th scope="col">Revision {{ compared.revision }}</th><th scope="col">Difference</th></tr></thead>
          <tbody>@for (row of comparisonRows(proposal, compared); track row[0]) {
            <tr><th scope="row">{{ row[0] }}</th><td style="white-space:pre-wrap;overflow-wrap:anywhere">{{ row[1] || 'Not offered' }}</td>
              <td style="white-space:pre-wrap;overflow-wrap:anywhere">{{ row[2] || 'Not offered' }}</td><td>{{ row[1] === row[2] ? 'Same' : 'Changed' }}</td></tr>
          }</tbody>
        </table></div>
      }
      @if (proposal.versions.length > 0) {
        <div class="table-scroll" tabindex="0" role="region" aria-label="Recorded proposal revisions">
          <table>
            <caption>Proposal revision history</caption>
            <thead><tr><th scope="col">Revision</th><th scope="col">State</th><th scope="col">Fee</th>
              <th scope="col">Created</th><th scope="col">Sent</th><th scope="col">Responded</th></tr></thead>
            <tbody>
              @for (version of proposal.versions; track version.id) {
                <tr>
                  <th scope="row">
                    @if (version.id === proposal.id) { Revision {{ version.revision }} · Current view }
                    @else { <a [routerLink]="['/app/practice/proposals', version.id]"
                              [queryParams]="{ section: 'history' }">Revision {{ version.revision }}</a> }
                  </th>
                  <td><audit-status [value]="version.status" /></td>
                  <td>{{ version.currency }} {{ version.fee | money:feePlaces(version.fee) }}</td>
                  <td><time [attr.datetime]="version.createdAt">{{ version.createdAt | utcTime }}</time></td>
                  <td>{{ version.sentAt | utcTime }}</td>
                  <td>{{ version.responseAt | utcTime }}</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      }
      </section>
    }
    @if (uncertain() && !revisionCreatePending()) {
      <button matButton [disabled]="busy() || loading()" (click)="refreshUncertainState()">
        Refresh persisted proposal state
      </button>
    }
    <p role="status">{{ commandStatus() }}</p>
  `,
})
export class ProposalDetail {
  private readonly http = inject(HttpClient);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  readonly feePlaces = proposalFeePlaces;
  readonly sections = proposalSections;
  readonly activeSection = signal<ProposalSection>('Overview');
  readonly opened = signal<ReadonlySet<string>>(new Set());
  readonly revisionOpen = signal(false);
  protected readonly refreshDocuments = signal(false);
  protected readonly refreshBilling = signal(false);

  quotationOutcomePending(): boolean {
    const quotation = this.quotationEditor();
    return quotation?.uncertain() === true || quotation?.busy() === true;
  }

  dispatchBasisPending(): boolean {
    const documents = this.documentEditor();
    return this.quotationOutcomePending() || documents?.uncertain() === true || documents?.busy() === true;
  }

  billingBasisPending(): boolean {
    return this.dispatchBasisPending() || this.busy() || this.uncertain();
  }

  quotationChanged(): void {
    const documents = this.documentEditor();
    if (documents) {
      documents.reviewed = false;
      this.refreshDocuments.set(true);
    }
    this.invalidateBilling();
    this.reviewed = false;
    this.load();
  }

  documentChanged(kind: 'quotation' | 'letter' | 'tender' | 'reconciled'): void {
    if (kind === 'quotation' || kind === 'reconciled') this.load();
    if (kind === 'letter' || kind === 'reconciled') this.invalidateBilling();
  }

  private invalidateBilling(): void {
    const fees = this.feeEditor();
    if (fees) {
      fees.reviewed = false;
      this.refreshBilling.set(true);
    }
  }

  panelId(section: ProposalSection): string {
    if (section === 'Billing') return 'proposal-fee-agreement';
    if (section === 'History') return 'proposal-revisions-heading';
    if (section === 'Overview' || section === 'Workflow') return 'proposal-' + section.toLowerCase() + '-heading';
    return 'proposal-panel-' + section;
  }
  private selectSection(section: ProposalSection): void {
    this.opened.update(opened => opened.has(section) ? opened : new Set([...opened, section]));
    this.activeSection.set(section);
  }
  navigateSection(section: ProposalSection): Promise<boolean> {
    if (section === this.activeSection()) return Promise.resolve(true);
    return this.router.navigate([], { relativeTo: this.route, queryParamsHandling: 'merge',
      queryParams: { section: section === 'Overview' ? null : section.toLowerCase() } });
  }
  async openSection(section: ProposalSection): Promise<void> {
    const id = this.id;
    const epoch = this.session.invalidation();
    if (!await this.navigateSection(section)) return;
    afterNextRender(() => {
      if (this.id !== id || this.session.invalidation() !== epoch || this.activeSection() !== section) return;
      const panel = this.host.nativeElement.querySelector<HTMLElement>('#' + this.panelId(section));
      const target = panel?.querySelector<HTMLElement>(section === 'Workflow' && this.revisionOpen()
        ? '.revision-editor summary' : 'h2');
      if (target) {
        target.tabIndex = -1;
        target.focus();
      }
    }, { injector: this.injector });
  }
  revisionDisclosureChanged(open: boolean): void {
    if (open !== this.revisionOpen()) {
      this.reviewed = false;
      this.revisionOpen.set(open);
    }
  }
  openWorkflow(revise = false): void {
    if (revise) this.revisionDisclosureChanged(true);
    void this.openSection('Workflow');
  }
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(SessionService);
  private readonly drafts = inject(Drafts);
  private readonly dialog = inject(MatDialog);
  protected readonly quotationEditor = viewChild(Quotation);
  protected readonly documentEditor = viewChild(CommercialDocuments);
  protected readonly feeEditor = viewChild(FeeAgreement);
  readonly tabDraft = new CommercialFormDraft(
    () => ({ ...this.draft, reason: this.reason }),
    (v) =>
      textFields(v, {
        serviceProfile: 100,
        scope: 10000,
        exclusions: 10000,
        deliverables: 10000,
        dependencies: 10000,
        timeline: 4000,
        fee: 40,
        currency: 3,
        periodStart: 10,
        periodEnd: 10,
        reason: 1000,
      }),
  );
  private editors() {
    return [this.quotationEditor(), this.documentEditor(), this.feeEditor()].filter(
      (x) => x !== undefined,
    );
  }
  saveTabDraft(): boolean {
    if (!this.data() || this.busy() || this.uncertain()) return false;
    const saved = this.tabDraft.save();
    this.commandStatus.set(
      saved
        ? 'Unsubmitted proposal fields saved without review confirmation.'
        : 'Tab draft could not be saved.',
    );
    return saved;
  }
  recoverTabDraft(): void {
    if (!this.data() || this.busy() || this.uncertain()) return;
    const fields = this.tabDraft.recover();
    if (fields) {
      const { reason, ...draft } = fields;
      this.draft = draft;
      this.reason = reason;
      this.reviewed = false;
      this.commandStatus.set(
        'Proposal fields recovered. Review the current revision and inputs again.',
      );
    } else this.commandStatus.set('No compatible proposal tab draft is available.');
  }
  @HostListener('window:beforeunload', ['$event'])
  beforeUnload(event: BeforeUnloadEvent): void {
    const editors = this.editors();
    if (this.busy() || this.uncertain() || this.tabDraft.dirty() ||
        editors.some((e) => e.busy() || e.uncertain() || e.tabDraft.dirty())) { event.preventDefault(); event.returnValue = ''; }
  }

  async confirmNavigation(): Promise<boolean> {
    const editors = this.editors();
    if (this.busy() || this.uncertain() || editors.some((e) => e.busy() || e.uncertain()))
      return false;
    const dirty = editors.filter((e) => e.tabDraft.dirty());
    if (!this.tabDraft.dirty() && !dirty.length) return true;
    const id = this.id,
      epoch = this.session.invalidation();
    const choice = await firstValueFrom(this.dialog.open(UnsavedChangesDialog).afterClosed());
    if (id !== this.id || epoch !== this.session.invalidation()) return true;
    if (choice === 'save') {
      const saved =
        (!this.tabDraft.dirty() || this.saveTabDraft()) && dirty.every((e) => e.saveTabDraft());
      if (!saved)
        this.commandStatus.set(
          'One or more drafts could not be saved. Keep this page open to retain the edits.',
        );
      return saved;
    }
    if (choice === 'discard')
      return this.tabDraft.discard() && dirty.every((e) => e.tabDraft.discard());
    return false;
  }
  private id = '';
  private request?: Subscription;
  private comparisonRequest?: Subscription;
  private comparisonToken = 0;
  readonly comparison = signal<Proposal | null>(null);
  readonly comparisonRevisionId = signal('');
  readonly comparisonLoading = signal(false);
  readonly comparisonMessage = signal('');
  private savedRevisionIntent: ProposalRevisionIntent | null = null;
  private revisionRequestId: string = crypto.randomUUID();
  readonly data = signal<Proposal | null>(null);
  readonly loading = signal(false);
  readonly error = signal('');
  readonly busy = signal(false);
  readonly uncertain = signal(false);
  readonly revisionCreatePending = signal(false);
  readonly recoverableRevisionCreate = signal(false);
  readonly commandStatus = signal('');
  reviewed = false;
  reason = '';
  respondentName = '';
  respondentEmail = '';
  evidenceReference = '';
  responseChannel = '';
  readonly responseChannels = RESPONSE_CHANNELS;
  channelLabel(value: string): string {
    return RESPONSE_CHANNELS.find((channel) => channel.value === value)?.label ?? value;
  }
  authorityBasisLabel(value: string | null): string {
    return value === 'CLIENT_COMMERCIAL_ROUTING'
      ? 'designated client COMMERCIAL contact frozen at dispatch'
      : value === 'PROSPECT_PRIMARY_CONTACT'
        ? 'prospect primary contact frozen at dispatch'
        : value === 'LEGACY_DISPATCH_SNAPSHOT'
          ? 'legacy dispatched recipient snapshot'
          : 'authority basis not recorded';
  }
  formatUtc(value: string): string {
    const timestamp = Date.parse(value);
    return Number.isFinite(timestamp)
      ? new Date(timestamp).toISOString().slice(0, 16).replace('T', ' ') + ' UTC'
      : 'Invalid expiry timestamp';
  }
  previewBasisLabel(value: string | null): string {
    return value === 'CLIENT_COMMERCIAL_ROUTING'
      ? 'Current designated client COMMERCIAL route'
      : value === 'PROSPECT_PRIMARY_CONTACT'
        ? 'Prospect primary contact; frozen on dispatch'
        : 'Authority basis not established';
  }
  legalName = '';
  draft = {
    serviceProfile: '',
    scope: '',
    exclusions: '',
    deliverables: '',
    dependencies: '',
    timeline: '',
    fee: '',
    currency: '',
    periodStart: '',
    periodEnd: '',
  };
  constructor() {
    let epoch = this.session.invalidation();
    let staff = this.session.current()?.staff;
    const route = this.route.paramMap.subscribe((p) => {
      this.reset();
      this.id = p.get('id') ?? '';
      this.selectSection(proposalSection(this.route.snapshot.queryParamMap.get('section')));
      this.load();
    });
    const section = this.route.queryParamMap.subscribe((query) =>
      this.selectSection(proposalSection(query.get('section'))));
    effect(() => {
      const nextEpoch = this.session.invalidation();
      const nextStaff = this.session.current()?.staff;
      if (epoch === nextEpoch && staff === nextStaff) return;
      epoch = nextEpoch;
      staff = nextStaff;
      untracked(() => {
        this.reset();
        if (staff) this.load();
      });
    });
    effect(() => {
      const section = this.activeSection();
      const documents = this.documentEditor();
      const fees = this.feeEditor();
      if (section === 'Documents' && this.refreshDocuments() && documents &&
          !documents.busy() && !documents.uncertain() && !this.quotationOutcomePending()) {
        untracked(() => {
          this.refreshDocuments.set(false);
          documents.load();
        });
      }
      if (section === 'Billing' && this.refreshBilling() && fees && !fees.busy() &&
          !fees.uncertain() && !this.billingBasisPending()) {
        untracked(() => {
          this.refreshBilling.set(false);
          fees.load();
        });
      }
    });
    inject(DestroyRef).onDestroy(() => {
      route.unsubscribe();
      section.unsubscribe();
      this.request?.unsubscribe();
      this.clearComparison();
    });
  }
  private reset(): void {
    this.activeSection.set('Overview');
    this.opened.set(new Set());
    this.revisionOpen.set(false);
    this.refreshDocuments.set(false);
    this.refreshBilling.set(false);
    this.clearComparison();
    this.tabDraft.reset();
    this.request?.unsubscribe();
    this.data.set(null);
    this.reviewed = false;
    this.busy.set(false);
    this.loading.set(false);
    this.draft = { serviceProfile: '', scope: '', exclusions: '', deliverables: '',
      dependencies: '', timeline: '', fee: '', currency: '', periodStart: '', periodEnd: '' };
    this.reason = '';
    this.respondentName = '';
    this.respondentEmail = '';
    this.evidenceReference = '';
    this.responseChannel = '';
    this.legalName = '';
    this.commandStatus.set('');
    this.uncertain.set(false);
    this.savedRevisionIntent = null;
    this.revisionCreatePending.set(false);
    this.recoverableRevisionCreate.set(false);
    this.revisionRequestId = crypto.randomUUID();
  }
  revise(): void {
    const proposal = this.data();
    if (!proposal || !this.reviewed || this.busy() || this.uncertain()) return;
    if (!exactDecimal(this.draft.fee)) {
      this.commandStatus.set('Enter an exact decimal fee.');
      return;
    }
    const intent: ProposalRevisionIntent = {
      proposalId: this.id,
      opportunityId: proposal.opportunityId,
      requestId: this.revisionRequestId,
      expectedRevision: proposal.revision,
      ...this.draft,
      submissionPending: true,
    };
    if (!this.persistRevisionIntent(intent)) {
      this.commandStatus.set('The reviewed revision could not be saved for safe recovery. No request was sent.');
      return;
    }
    this.savedRevisionIntent = intent;
    this.revisionCreatePending.set(true);
    this.recoverableRevisionCreate.set(false);
    this.sendRevisionIntent(intent);
  }
  private static validRevisionIntent(value: unknown): ProposalRevisionIntent | null {
    if (!value || typeof value !== 'object' || Array.isArray(value)) return null;
    const v = value as Record<string, unknown>;
    const text = (key: string, max: number) =>
      typeof v[key] === 'string' && v[key].length <= max ? v[key] as string : null;
    const proposalId = text('proposalId', 36);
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
    const fee = text('fee', 40);
    const currency = text('currency', 3);
    const periodStart = text('periodStart', 10);
    const periodEnd = text('periodEnd', 10);
    if (
      !proposalId || !guidPattern.test(proposalId) ||
      !opportunityId || !guidPattern.test(opportunityId) ||
      !requestId || !guidPattern.test(requestId) ||
      !expectedRevision || !/^\d{1,19}$/.test(expectedRevision) ||
      !serviceProfile || !serviceProfile.trim() || scope === null ||
      exclusions === null || !deliverables || !deliverables.trim() || dependencies === null || timeline === null ||
      !fee || !exactDecimal(fee) || !currency || !/^[A-Za-z]{3}$/.test(currency) ||
      !periodStart || !/^\d{4}-\d{2}-\d{2}$/.test(periodStart) ||
      !periodEnd || !/^\d{4}-\d{2}-\d{2}$/.test(periodEnd) ||
      v['submissionPending'] !== true
    ) return null;
    return {
      proposalId, opportunityId, requestId, expectedRevision, serviceProfile, scope,
      exclusions, deliverables, dependencies, timeline, fee, currency, periodStart, periodEnd,
      submissionPending: true,
    };
  }
  private revisionIntentScope(): string {
    return 'commercial-proposal-revision:' + this.id;
  }
  private sameRevisionIntent(a: ProposalRevisionIntent, b: ProposalRevisionIntent): boolean {
    return a.proposalId === b.proposalId && a.opportunityId === b.opportunityId &&
      a.requestId === b.requestId && a.expectedRevision === b.expectedRevision &&
      a.serviceProfile === b.serviceProfile && a.scope === b.scope &&
      a.exclusions === b.exclusions && a.deliverables === b.deliverables &&
      a.dependencies === b.dependencies && a.timeline === b.timeline && a.fee === b.fee && a.currency === b.currency &&
      a.periodStart === b.periodStart && a.periodEnd === b.periodEnd &&
      a.submissionPending === b.submissionPending;
  }
  private persistRevisionIntent(intent: ProposalRevisionIntent): boolean {
    this.drafts.save(this.revisionIntentScope(), intent);
    const saved = this.drafts.load(this.revisionIntentScope(), ProposalDetail.validRevisionIntent);
    return !!saved && this.sameRevisionIntent(saved, intent);
  }
  private clearRevisionIntent(): void {
    this.drafts.clear(this.revisionIntentScope());
    this.savedRevisionIntent = null;
    this.revisionCreatePending.set(false);
    this.recoverableRevisionCreate.set(false);
    this.revisionRequestId = crypto.randomUUID();
  }
  checkSavedRevisionRequest(): void {
    if (!this.revisionCreatePending() || this.busy()) return;
    this.commandStatus.set('Checking persisted proposal revisions…');
    this.load();
  }
  resolveSavedRevisionRequest(): void {
    const intent = this.savedRevisionIntent;
    if (!intent || !this.recoverableRevisionCreate() || !this.reviewed || this.busy()) return;
    this.sendRevisionIntent(intent);
  }
  private reconcileRevisionIntent(proposal: Proposal): void {
    let intent = this.savedRevisionIntent;
    if (!intent) {
      intent = this.drafts.load(this.revisionIntentScope(), ProposalDetail.validRevisionIntent);
      if (!intent) return;
      this.savedRevisionIntent = intent;
    }
    if (intent.proposalId.toLowerCase() !== this.id.toLowerCase() ||
        intent.opportunityId.toLowerCase() !== proposal.opportunityId.toLowerCase()) {
      this.clearRevisionIntent();
      this.commandStatus.set('The saved revision belongs to a different proposal context and was cleared.');
      return;
    }
    this.revisionRequestId = intent.requestId;
    this.revisionCreatePending.set(true);
    const persisted = proposal.versions.find(v => v.id.toLowerCase() === intent!.requestId.toLowerCase());
    if (persisted) {
      this.clearRevisionIntent();
      this.tabDraft.submitted();
      this.uncertain.set(false);
      this.reviewed = false;
      this.commandStatus.set('Persisted proposal revision found. Opening it.');
      void this.router.navigate(['/app/practice/proposals', persisted.id]);
      return;
    }
    const latest = proposal.versions.reduce(
      (current, version) => BigInt(version.revision) > BigInt(current.revision) ? version : current,
      { id: proposal.id, revision: proposal.revision } as History,
    );
    if (latest.revision === intent.expectedRevision) {
      this.draft = {
        serviceProfile: intent.serviceProfile, scope: intent.scope, exclusions: intent.exclusions,
        deliverables: intent.deliverables, dependencies: intent.dependencies, timeline: intent.timeline, fee: intent.fee,
        currency: intent.currency, periodStart: intent.periodStart, periodEnd: intent.periodEnd,
      };
      this.reviewed = false;
      this.recoverableRevisionCreate.set(true);
      this.uncertain.set(true);
      this.commandStatus.set('No matching revision was found. Review the unchanged saved terms before retrying.');
      return;
    }
    this.clearRevisionIntent();
    this.tabDraft.submitted();
    this.uncertain.set(false);
    this.reviewed = false;
    this.commandStatus.set('The proposal changed while this request was unresolved. No retry was sent.');
    if (latest.id.toLowerCase() !== this.id.toLowerCase())
      void this.router.navigate(['/app/practice/proposals', latest.id]);
  }
  private sendRevisionIntent(intent: ProposalRevisionIntent): void {
    if (!this.data() || this.busy()) return;
    const id = this.id;
    const generation = this.session.invalidation();
    this.busy.set(true);
    this.uncertain.set(false);
    this.recoverableRevisionCreate.set(false);
    this.commandStatus.set('Saving reviewed proposal revision…');
    this.http
      .post<unknown>('/api/ui/opportunities/' + intent.opportunityId + '/proposals', {
        requestId: intent.requestId,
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
        expectedRevision: intent.expectedRevision,
      })
      .pipe(timeout(15000))
      .subscribe({
        next: (value) => {
          if (id !== this.id || generation !== this.session.invalidation()) return;
          this.busy.set(false);
          const result = value as { id?: unknown };
          if (typeof result?.id !== 'string' ||
              result.id.toLowerCase() !== intent.requestId.toLowerCase()) {
            this.uncertain.set(true);
            this.commandStatus.set('Outcome unconfirmed. Check persisted proposal revisions.');
            return;
          }
          this.clearRevisionIntent();
          this.tabDraft.submitted();
          this.reviewed = false;
          this.uncertain.set(false);
          this.commandStatus.set('Proposal revision recorded.');
          void this.router.navigate(['/app/practice/proposals', result.id]);
        },
        error: (failure) => {
          if (id !== this.id || generation !== this.session.invalidation()) return;
          this.busy.set(false);
          if (failure.status >= 400 && failure.status < 500) {
            this.clearRevisionIntent();
            this.uncertain.set(false);
            this.reviewed = false;
            this.commandStatus.set('Revision refused. Review the current proposal and terms before another request.');
            this.load();
          } else {
            this.revisionCreatePending.set(true);
            this.recoverableRevisionCreate.set(false);
            this.uncertain.set(true);
            this.commandStatus.set('Outcome unconfirmed. Check persisted proposal revisions before retrying.');
          }
          if (failure.status === 401) this.session.clear();
        },
      });
  }
  refreshUncertainState(): void {
    if (!this.uncertain() || this.revisionCreatePending() || this.busy()) return;
    this.commandStatus.set('Refreshing persisted proposal state…');
    this.load();
  }
  /** Records the client response bound to the exact dispatched offer identity (STE 4.1.3). */
  recordResponse(decision: 'ACCEPTED' | 'DECLINED'): void {
    const proposal = this.data();
    if (!proposal || !this.reviewed || this.busy() || this.uncertain()) return;
    if (
      !this.respondentName.trim() || !this.respondentEmail.trim() || !proposal.sentOfferSha256 ||
      (decision === 'ACCEPTED' && (!this.evidenceReference.trim() || !isResponseChannel(this.responseChannel))) ||
      (decision === 'DECLINED' && !this.reason.trim())
    )
      return;
    this.action('response', {
      decision,
      reason: this.reason,
      offerSha256: proposal.sentOfferSha256,
      respondentName: this.respondentName.trim(),
      respondentEmail: this.respondentEmail.trim(),
      evidenceReference: this.evidenceReference.trim() || null,
      channel: isResponseChannel(this.responseChannel) ? this.responseChannel : null,
    });
  }
  action(path: string, body: object = {}): void {
    if (!this.data() || !this.reviewed || this.busy() || this.uncertain() || this.revisionOpen()) return;
    if (path === 'sent' && (this.loading() || this.dispatchBasisPending() || !this.data()?.dispatchPreview.canQueue)) return;
    const id = this.id;
    const generation = this.session.invalidation();
    this.busy.set(true);
    this.commandStatus.set('Saving commercial action…');
    this.http
      .post('/api/ui/proposals/' + id + '/' + path, body)
      .pipe(timeout(15000))
      .subscribe({
        next: () => {
          if (id !== this.id || generation !== this.session.invalidation()) return;
          this.busy.set(false);
          this.reviewed = false;
          this.commandStatus.set('Commercial action recorded.');
          if (path === 'response') this.invalidateBilling();
          this.load();
        },
        error: (failure) => {
          if (id !== this.id || generation !== this.session.invalidation()) return;
          this.busy.set(false);
          if (failure.status >= 400 && failure.status < 500)
            this.commandStatus.set(
              'Action refused. Check current scope, revision, independent review and quotation approval.',
            );
          else {
            this.uncertain.set(true);
            this.commandStatus.set(
              'Outcome unconfirmed. Refresh and review the persisted proposal before another action.',
            );
          }
          if (failure.status === 401) this.session.clear();
        },
      });
  }
  clearComparison(): void {
    this.comparisonRequest?.unsubscribe();
    this.comparisonToken++;
    this.comparison.set(null);
    this.comparisonRevisionId.set('');
    this.comparisonLoading.set(false);
    this.comparisonMessage.set('');
  }
  compareRevision(revisionId: string): void {
    this.clearComparison();
    const current = this.data();
    const selected = current?.versions.find(v => v.id.toLowerCase() === revisionId.toLowerCase());
    if (!revisionId) return;
    if (!current || !selected || selected.id === current.id || !this.session.current()?.staff) {
      this.comparisonMessage.set('Choose a recorded revision of this opportunity.');
      return;
    }
    this.comparisonRevisionId.set(selected.id);
    this.comparisonLoading.set(true);
    const ticket = this.comparisonToken, generation = this.session.invalidation();
    this.comparisonRequest = this.http.get<unknown>('/api/ui/proposals/' + selected.id).pipe(timeout(15000)).subscribe({
      next: value => {
        if (ticket !== this.comparisonToken || generation !== this.session.invalidation()) return;
        try {
          const compared = decodeProposal(value);
          if (compared.id.toLowerCase() !== selected.id.toLowerCase() || compared.opportunityId !== current.opportunityId ||
              compared.revision !== selected.revision) throw new Error('Wrong comparison identity.');
          this.comparison.set(compared);
        } catch {
          this.comparisonMessage.set('The returned revision does not match this opportunity. No comparison is shown.');
        }
        this.comparisonLoading.set(false);
      },
      error: failure => {
        if (ticket !== this.comparisonToken || generation !== this.session.invalidation()) return;
        this.comparisonLoading.set(false);
        this.comparisonMessage.set('Selected revision is unavailable. Retry its authorized read.');
        if (failure.status === 401 || failure.status === 403) {
          this.data.set(null);
          this.reviewed = false;
          this.error.set('Proposal unavailable. Current firm-wide commercial access is required.');
          if (failure.status === 401) this.session.clear();
        }
      },
    });
  }
  comparisonRows(current: Proposal, compared: Proposal): [string, string, string][] {
    return [
      ['Scope', current.scope, compared.scope], ['Service profile', current.serviceProfile, compared.serviceProfile],
      ['Period', current.periodStart + ' to ' + current.periodEnd, compared.periodStart + ' to ' + compared.periodEnd],
      ['Currency', current.currency, compared.currency], ['Fee', current.fee, compared.fee],
      ['Deliverables', current.deliverables, compared.deliverables], ['Timeline', current.timeline, compared.timeline],
      ['Exclusions', current.exclusions, compared.exclusions], ['Dependencies', current.dependencies, compared.dependencies],
    ];
  }
  load(): void {
    this.clearComparison();
    this.request?.unsubscribe();
    const preserveDraft = this.tabDraft.dirty();
    const pendingDraft = { ...this.draft };
    const wasUncertain = this.uncertain();
    const statusBeforeLoad = this.commandStatus();
    this.error.set('');
    if (!guidPattern.test(this.id) || !this.session.current()?.staff) return;
    const generation = this.session.invalidation();
    this.loading.set(true);
    this.request = this.http
      .get<unknown>('/api/ui/proposals/' + this.id)
      .pipe(timeout(15000))
      .subscribe({
        next: (value) => {
          if (generation !== this.session.invalidation()) return;
          try {
            const p = decodeProposal(value);
            if (p.id.toLowerCase() !== this.id.toLowerCase()) throw new Error('Wrong proposal identity.');
            this.data.set(p);
            this.draft = {
              serviceProfile: p.serviceProfile,
              scope: p.scope,
              exclusions: p.exclusions,
              deliverables: p.deliverables,
              dependencies: p.dependencies,
              timeline: p.timeline,
              fee: p.fee,
              currency: p.currency,
              periodStart: p.periodStart,
              periodEnd: p.periodEnd,
            };
            if (preserveDraft) this.draft = pendingDraft;
            else this.tabDraft.reset();
            this.reviewed = false;
            if (!this.legalName) this.legalName = p.leadName;
            void this.tabDraft.bind(`commercial-proposal:${p.id}`, p);
            this.reconcileRevisionIntent(p);
            if (wasUncertain && !this.revisionCreatePending() &&
                statusBeforeLoad === 'Refreshing persisted proposal state…') {
              this.uncertain.set(false);
              this.commandStatus.set('Persisted proposal state refreshed. Review it before another action.');
            }
          } catch {
            this.data.set(null);
            this.error.set('Proposal returned an unsupported response.');
          }
          this.loading.set(false);
        },
        error: (failure) => {
          this.loading.set(false);
          this.data.set(null);
          this.error.set('Proposal unavailable. Current firm-wide commercial access is required.');
          if (failure.status === 401) this.session.clear();
        },
      });
  }
}
