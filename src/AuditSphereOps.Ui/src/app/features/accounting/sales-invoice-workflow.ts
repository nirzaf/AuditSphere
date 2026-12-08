import { Component, DestroyRef, effect, inject, input, output, signal, untracked } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { Subscription, timeout } from 'rxjs';
import { guidPattern } from '../../core/contracts';
import { SessionService } from '../../core/session';

interface PostingLine { lineNumber: number; accountId: string; accountCode: string; accountName: string; description: string; debit: string; credit: string }
interface Manifest {
  version: string; draftId: string; draftHash: string; profileId: string; profileRevision: string;
  receivableRoleId: string; receivableDecisionId: string; receivableAccountId: string; noTaxReason: string;
  sourceReceiptId: string | null; sourceReceiptHash: string | null; sourceBasis: string; mandateId: string;
  mandateGeneration: string; lines: PostingLine[];
}
interface SubmissionPreview { invoiceId: string; draftId: string; draftRevision: string; submissionId: null; currency: string; gross: string; digest: string; manifest: Manifest }
interface ReviewPreview { invoiceId: string; submissionId: string; journalId: string; journalRevision: string; digest: string; canPost: boolean; postingBlock: string | null; reviewContextJson: string; manifest: Manifest }
export interface SalesInvoiceLifecycle {
  invoiceId: string; clientId: string; draftRevision: string; state: 'DRAFT' | 'SUBMITTED' | 'RETURNED' | 'POSTED';
  bookkeepingActive: boolean; canRevise: boolean; canSubmit: boolean; canReview: boolean;
  posted: boolean; issued: false; deliveryState: 'NOT_REQUESTED'; submissionId: string | null; journalId: string | null;
  journalRevision: string | null; makerId: string | null; decision: 'APPROVE' | 'RETURN' | null; decisionReason: string | null;
  manifestHash: string | null; manifest: Manifest | null; openAmount: string | null; dueDate: string | null;
  periodId: string; currency: string; sourceLines: { lineNumber: number; description: string; accountCode: string; amount: string }[];
}
interface Receipt { commandId: string; invoiceId: string; submissionId: string; kind: 'SUBMIT' | 'REVIEW'; actorUserId: string; intentHash: string; outcome: 'SUBMITTED' | 'POSTED' | 'RETURNED'; decisionId: string | null }
interface Pending { client: string; invoice: string; actor: string; kind: 'SUBMIT' | 'REVIEW'; body: Record<string, unknown> }
const hash = /^[a-f0-9]{64}$/;
const revision = /^[1-9]\d{0,18}$/;
const exactMoney = /^(?:0|[1-9]\d{0,12})(?:\.\d{1,6})?$/;
const uuid = (v: unknown): v is string => typeof v === 'string' && guidPattern.test(v);
const exactRevision = (v: unknown): v is string => typeof v === 'string' && revision.test(v);
const money = (v: unknown): v is string => typeof v === 'string' && exactMoney.test(v);
const minor = (v: string): bigint => { const [whole, fraction = ''] = v.split('.'); return BigInt(whole) * 1000000n + BigInt(fraction.padEnd(6, '0')); };
const text = (v: unknown, max = 2000): v is string => typeof v === 'string' && v.length <= max && !!v.trim();
const object = (v: unknown): v is Record<string, unknown> => !!v && typeof v === 'object' && !Array.isArray(v);
const dateOnly = (v: unknown): v is string => {
  if (typeof v !== 'string' || !/^\d{4}-\d{2}-\d{2}$/.test(v) || Number(v.slice(0, 4)) < 1) return false;
  const date = new Date(`${v}T00:00:00.000Z`);
  return !Number.isNaN(date.getTime()) && date.toISOString().slice(0, 10) === v;
};
function decodeManifest(value: unknown): Manifest {
  if (!object(value)) throw new Error('Missing manifest');
  const m = value as unknown as Manifest;
  if (m.version !== 'client-sales-submission-v1' || ![m.draftId, m.profileId, m.receivableRoleId, m.receivableDecisionId, m.receivableAccountId, m.mandateId].every(uuid) ||
      ![m.draftHash].every(x => typeof x === 'string' && hash.test(x)) || !exactRevision(m.profileRevision) || !exactRevision(m.mandateGeneration) || typeof m.noTaxReason !== 'string' || m.noTaxReason.length > 2000 ||
      typeof m.sourceBasis !== 'string' || m.sourceBasis.length > 2000 ||
      (m.sourceReceiptId === null ? m.sourceReceiptHash !== null || !m.sourceBasis.trim() : !uuid(m.sourceReceiptId) || typeof m.sourceReceiptHash !== 'string' || !hash.test(m.sourceReceiptHash)) ||
      !Array.isArray(m.lines) || m.lines.length < 2 || m.lines.length > 101) throw new Error('Invalid retained posting context');
  let debit = 0n, credit = 0n;
  for (const [i, l] of m.lines.entries()) {
    if (!object(l) || l.lineNumber !== i + 1 || !uuid(l.accountId) || !text(l.accountCode, 100) || !text(l.accountName, 200) || !text(l.description) || !money(l.debit) || !money(l.credit)) throw new Error('Invalid exact posting line');
    const d = minor(l.debit), c = minor(l.credit);
    if ((d > 0n) === (c > 0n) || (i === 0 ? l.accountId !== m.receivableAccountId || c !== 0n : d !== 0n)) throw new Error('Invalid invoice posting direction');
    debit += d; credit += c;
  }
  if (debit !== credit || new Set(m.lines.map(l => l.accountId)).size !== m.lines.length) throw new Error('Invalid posting controls');
  return m;
}
export function decodeInvoiceLifecycle(value: unknown, client: string, invoice: string): SalesInvoiceLifecycle {
  if (!object(value)) throw new Error('Missing lifecycle');
  const w = value as unknown as SalesInvoiceLifecycle;
  if (w.clientId !== client || w.invoiceId !== invoice || !uuid(invoice) || !uuid(client) || !exactRevision(w.draftRevision) ||
      !['DRAFT', 'SUBMITTED', 'RETURNED', 'POSTED'].includes(w.state) || ![w.bookkeepingActive, w.canRevise, w.canSubmit, w.canReview, w.posted].every(x => typeof x === 'boolean') ||
      w.issued !== false || w.deliveryState !== 'NOT_REQUESTED' || w.posted !== (w.state === 'POSTED') || !uuid(w.makerId) ||
      !uuid(w.periodId) || typeof w.currency !== 'string' || !/^[A-Z]{3}$/.test(w.currency) || !Array.isArray(w.sourceLines) || w.sourceLines.length > 100 || w.sourceLines.some((line, i) => !object(line) || line.lineNumber !== i + 1 || !text(line.description) || !text(line.accountCode, 100) || !money(line.amount)) ||
      (w.canRevise || w.canSubmit) && (!w.bookkeepingActive || !['DRAFT', 'RETURNED'].includes(w.state)) || w.canReview && (!w.bookkeepingActive || w.state !== 'SUBMITTED')) throw new Error('Invalid scoped invoice lifecycle');
  if (w.state === 'DRAFT' && w.submissionId === null) {
    if ([w.journalId, w.journalRevision, w.decision, w.decisionReason, w.manifestHash, w.manifest, w.openAmount, w.dueDate].some(x => x !== null)) throw new Error('Unexpected draft posting');
  } else {
    if (!uuid(w.submissionId) || !uuid(w.journalId) || !exactRevision(w.journalRevision) || typeof w.manifestHash !== 'string' || !hash.test(w.manifestHash)) throw new Error('Invalid invoice journal linkage');
    decodeManifest(w.manifest);
    if (w.state === 'SUBMITTED' ? w.decision !== null || w.decisionReason !== null : w.decision !== (w.posted ? 'APPROVE' : 'RETURN') || !text(w.decisionReason)) throw new Error('Invalid retained invoice decision');
    if (w.posted ? !money(w.openAmount) || typeof w.dueDate !== 'string' || !/^\d{4}-\d{2}-\d{2}$/.test(w.dueDate) : w.openAmount !== null || w.dueDate !== null) throw new Error('Invalid open-item origin');
  }
  return w;
}

interface CreditRow { creditNoteId: string; creditNoteReference: string; submissionId: string; state: 'SUBMITTED' | 'POSTED' | 'RETURNED'; currency: string; amount: string; postingDate: string; reason: string; makerId: string; decision: 'APPROVE' | 'RETURN' | null; decisionReason: string | null; unappliedCustomerCredit: boolean; journalId: string | null }
interface CreditPostingLine { lineNumber: number; originalLineNumber: number; accountId: string; accountCode: string; accountName: string; description: string; debit: string; credit: string; creditAmount: string }
interface CreditManifest {
  version: string; creditNoteId: string; creditNoteReference: string; invoiceId: string; originalSubmissionId: string;
  originalOpenItemId: string; customerId: string; currency: string; originalManifestHash: string; originalTaxTreatment: string;
  profileId: string; profileRevision: string; receivableRoleId: string; receivableAccountId: string; periodId: string;
  postingDate: string; mandateId: string; mandateGeneration: string; reason: string; sourceReceiptId: string | null;
  sourceReceiptHash: string | null; sourceBasis: string; totalCredit: string; lines: CreditPostingLine[];
}
interface CreditRequest { creditNoteId: string; creditNoteReference: string; periodId: string; postingDate: string; reason: string; sourceReceiptId: string | null; sourceBasis: string; lines: { originalLineNumber: number; amount: string }[] }
interface CreditPreview { creditNoteId: string; invoiceId: string; creditNoteReference: string; currency: string; totalCredit: string; digest: string; originalAmount: string; previouslyCredited: string; remainingCreditLimit: string; lines: CreditPostingLine[]; manifest: CreditManifest }
interface CreditReview { creditNoteId: string; invoiceId: string; submissionId: string; journalId: string; journalRevision: string; digest: string; canPost: boolean; postingBlock: string | null; reviewContextJson: string; manifest: CreditManifest }
interface CreditCommandReceipt { commandId: string; creditNoteId: string; invoiceId: string; submissionId: string; kind: 'SUBMIT' | 'REVIEW'; actorUserId: string; intentHash: string; outcome: 'SUBMITTED' | 'POSTED' | 'RETURNED'; decisionId: string | null }
interface CreditRecoveryReference { version: 1; firm: string; client: string; invoice: string; creditNoteId: string; submissionId: string | null; actor: string; commandId: string; kind: 'SUBMIT' | 'REVIEW'; outcome: CreditCommandReceipt['outcome']; previewDigest: string }
interface PendingCreditCommand extends CreditRecoveryReference { body: Record<string, unknown> | null }
const creditRecoveryKey = (firm: string, client: string, invoice: string, actor: string) => `auditsphere.sales-credit-command.v1:${firm}:${client}:${invoice}:${actor}`;
function decodeCreditRecoveryReference(value: unknown, firm: string, client: string, invoice: string, actor: string): CreditRecoveryReference {
  if (!object(value)) throw new Error('Invalid recovery reference');
  const ref = value as unknown as CreditRecoveryReference;
  if (ref.version !== 1 || ref.firm !== firm || ref.client !== client || ref.invoice !== invoice || ref.actor !== actor ||
      ![ref.firm, ref.client, ref.invoice, ref.actor, ref.creditNoteId, ref.commandId].every(uuid) ||
      typeof ref.previewDigest !== 'string' || !hash.test(ref.previewDigest) ||
      (ref.kind === 'SUBMIT' ? ref.submissionId !== null || ref.outcome !== 'SUBMITTED' :
        ref.kind !== 'REVIEW' || !uuid(ref.submissionId) || !['POSTED', 'RETURNED'].includes(ref.outcome)) ||
      Object.keys(value).some(key => !['version', 'firm', 'client', 'invoice', 'creditNoteId', 'submissionId', 'actor', 'commandId', 'kind', 'outcome', 'previewDigest'].includes(key)))
    throw new Error('Invalid scoped recovery reference');
  return ref;
}

function decodeCreditPostingLines(value: unknown, totalCredit: string, receivableAccountId: string): CreditPostingLine[] {
  if (!Array.isArray(value) || value.length < 2 || value.length > 100 || !money(totalCredit) || minor(totalCredit) <= 0n || !uuid(receivableAccountId))
    throw new Error('Invalid credit-note posting lines');
  const lines: CreditPostingLine[] = [];
  let debitTotal = 0n, creditTotal = 0n, revenueAmountTotal = 0n, receivableLines = 0;
  const originalLines = new Set<number>();
  for (const [i, raw] of value.entries()) {
    if (!object(raw)) throw new Error('Invalid credit-note posting line');
    const line = raw as unknown as CreditPostingLine;
    if (line.lineNumber !== i + 1 || !Number.isSafeInteger(line.originalLineNumber) || line.originalLineNumber < 0 ||
        !uuid(line.accountId) || !text(line.accountCode, 100) || !text(line.accountName, 200) || !text(line.description) ||
        !money(line.debit) || !money(line.credit) || !money(line.creditAmount)) throw new Error('Invalid exact credit-note posting line');
    const debit = minor(line.debit), credit = minor(line.credit), amount = minor(line.creditAmount);
    if (line.originalLineNumber === 0) {
      receivableLines++;
      if (i !== value.length - 1 || line.accountId !== receivableAccountId || debit !== 0n || credit <= 0n || amount !== credit || amount !== minor(totalCredit))
        throw new Error('Invalid credit-note receivable direction');
    } else {
      if (line.accountId === receivableAccountId || originalLines.has(line.originalLineNumber) || debit <= 0n || credit !== 0n || amount !== debit)
        throw new Error('Invalid credit-note revenue reversal');
      originalLines.add(line.originalLineNumber);
      revenueAmountTotal += amount;
    }
    debitTotal += debit; creditTotal += credit; lines.push(line);
  }
  if (receivableLines !== 1 || debitTotal !== creditTotal || creditTotal !== minor(totalCredit) || revenueAmountTotal !== minor(totalCredit))
    throw new Error('Credit-note posting lines do not balance to the exact credit');
  return lines;
}

function decodeCreditManifest(value: unknown): CreditManifest {
  if (!object(value)) throw new Error('Missing credit-note manifest');
  const manifest = value as unknown as CreditManifest;
  if (manifest.version !== 'client-sales-credit-v1' ||
      ![manifest.creditNoteId, manifest.invoiceId, manifest.originalSubmissionId, manifest.originalOpenItemId,
        manifest.customerId, manifest.profileId, manifest.receivableRoleId, manifest.receivableAccountId,
        manifest.periodId, manifest.mandateId].every(uuid) ||
      !text(manifest.creditNoteReference, 100) || !/^[A-Z]{3}$/.test(manifest.currency) ||
      !hash.test(manifest.originalManifestHash) || manifest.originalTaxTreatment !== 'NONE' ||
      !exactRevision(manifest.profileRevision) || !exactRevision(manifest.mandateGeneration) ||
      !dateOnly(manifest.postingDate) || !text(manifest.reason) ||
      typeof manifest.sourceBasis !== 'string' || manifest.sourceBasis.length > 2000 ||
      (manifest.sourceReceiptId === null ? manifest.sourceReceiptHash !== null || !text(manifest.sourceBasis) :
        !uuid(manifest.sourceReceiptId) || typeof manifest.sourceReceiptHash !== 'string' || !hash.test(manifest.sourceReceiptHash)) ||
      !money(manifest.totalCredit) || minor(manifest.totalCredit) <= 0n) throw new Error('Invalid retained credit-note context');
  return { ...manifest, lines: decodeCreditPostingLines(manifest.lines, manifest.totalCredit, manifest.receivableAccountId) };
}

export function decodeSalesCreditHistory(value: unknown, invoice: string, currency: string): CreditRow[] {
  if (!uuid(invoice) || !/^[A-Z]{3}$/.test(currency) || !Array.isArray(value) || value.length > 100)
    throw new Error('Invalid credit-note history');
  const rows: CreditRow[] = value.map(raw => {
    if (!object(raw)) throw new Error('Invalid credit-note history row');
    const row = raw as unknown as CreditRow;
    if (!uuid(row.creditNoteId) || !uuid(row.submissionId) || !text(row.creditNoteReference, 100) ||
        !['SUBMITTED', 'POSTED', 'RETURNED'].includes(row.state) || row.currency !== currency || !money(row.amount) || minor(row.amount) <= 0n ||
        !dateOnly(row.postingDate) || !text(row.reason) || !uuid(row.makerId) ||
        (row.decision !== null && row.decision !== 'APPROVE' && row.decision !== 'RETURN') ||
        (row.decisionReason !== null && !text(row.decisionReason)) || typeof row.unappliedCustomerCredit !== 'boolean' ||
        (row.journalId !== null && !uuid(row.journalId))) throw new Error('Invalid credit-note history row');
    if (row.state === 'SUBMITTED' ? row.decision !== null || row.decisionReason !== null || row.unappliedCustomerCredit :
        row.state === 'POSTED' ? row.decision !== 'APPROVE' || !text(row.decisionReason) || !row.unappliedCustomerCredit || !uuid(row.journalId) :
          row.decision !== 'RETURN' || !text(row.decisionReason) || row.unappliedCustomerCredit || !uuid(row.journalId))
      throw new Error('Inconsistent credit-note history state');
    return row;
  });
  if (new Set(rows.map(row => row.creditNoteId)).size !== rows.length || new Set(rows.map(row => row.submissionId)).size !== rows.length)
    throw new Error('Duplicate credit-note history identity');
  return rows;
}

export function decodeSalesCreditPreview(value: unknown, invoice: string, currency: string, expected: CreditRequest): CreditPreview {
  if (!object(value) || !uuid(invoice) || !/^[A-Z]{3}$/.test(currency) || !uuid(expected.creditNoteId) || !uuid(expected.periodId) ||
      !text(expected.creditNoteReference, 100) || !dateOnly(expected.postingDate) || !text(expected.reason) ||
      typeof expected.sourceBasis !== 'string' || expected.sourceBasis.length > 2000 ||
      (expected.sourceReceiptId === null ? !text(expected.sourceBasis) : !uuid(expected.sourceReceiptId)) ||
      !Array.isArray(expected.lines) || expected.lines.length < 1 || expected.lines.length > 99)
    throw new Error('Missing credit-note preview or exact request intent');
  const preview = value as unknown as CreditPreview;
  const manifest = decodeCreditManifest(preview.manifest);
  const lines = decodeCreditPostingLines(preview.lines, manifest.totalCredit, manifest.receivableAccountId);
  if (!uuid(preview.creditNoteId) || preview.creditNoteId !== expected.creditNoteId || preview.invoiceId !== invoice ||
      preview.creditNoteReference !== expected.creditNoteReference || preview.currency !== currency ||
      !money(preview.totalCredit) || preview.totalCredit !== manifest.totalCredit || !hash.test(preview.digest) ||
      !money(preview.originalAmount) || minor(preview.originalAmount) <= 0n || !money(preview.previouslyCredited) ||
      !money(preview.remainingCreditLimit) || minor(preview.previouslyCredited) + minor(preview.remainingCreditLimit) !== minor(preview.originalAmount) ||
      minor(preview.totalCredit) > minor(preview.remainingCreditLimit) ||
      manifest.creditNoteId !== expected.creditNoteId || manifest.invoiceId !== invoice ||
      manifest.creditNoteReference !== expected.creditNoteReference || manifest.currency !== currency ||
      manifest.periodId !== expected.periodId || manifest.postingDate !== expected.postingDate || manifest.reason !== expected.reason ||
      manifest.sourceReceiptId !== expected.sourceReceiptId || manifest.sourceBasis !== expected.sourceBasis ||
      !sameCreditPostingLines(lines, manifest.lines)) throw new Error('Credit-note preview does not match the requested invoice intent');
  const requestedLines = new Map<number, bigint>();
  for (const line of expected.lines) {
    if (!Number.isSafeInteger(line.originalLineNumber) || line.originalLineNumber < 1 || !money(line.amount) || minor(line.amount) <= 0n || requestedLines.has(line.originalLineNumber))
      throw new Error('Invalid exact credit-note request lines');
    requestedLines.set(line.originalLineNumber, minor(line.amount));
  }
  const revenueLines = manifest.lines.filter(line => line.originalLineNumber > 0);
  if (!requestedLines.size || revenueLines.length !== requestedLines.size || revenueLines.some(line => requestedLines.get(line.originalLineNumber) !== minor(line.creditAmount)) ||
      [...requestedLines.values()].reduce((sum, amount) => sum + amount, 0n) !== minor(preview.totalCredit))
    throw new Error('Credit-note preview line amounts do not match the request');
  return { ...preview, lines, manifest };
}

function sameCreditPostingLines(left: CreditPostingLine[], right: CreditPostingLine[]): boolean {
  return left.length === right.length && left.every((line, i) => {
    const other = right[i];
    return line.lineNumber === other.lineNumber && line.originalLineNumber === other.originalLineNumber && line.accountId === other.accountId &&
      line.accountCode === other.accountCode && line.accountName === other.accountName && line.description === other.description &&
      line.debit === other.debit && line.credit === other.credit && line.creditAmount === other.creditAmount;
  });
}

export function decodeSalesCreditReviewPreview(value: unknown, row: CreditRow, invoice: string,
    firm: string, client: string, actor: string): CreditReview {
  const [validatedRow] = decodeSalesCreditHistory([row], invoice, row.currency);
  if (!object(value) || !uuid(invoice) || validatedRow.state !== 'SUBMITTED' || validatedRow.decision !== null || !uuid(validatedRow.journalId) ||
      ![firm, client, actor].every(uuid) || validatedRow.makerId === actor) throw new Error('Invalid credit-note review context');
  row = validatedRow;
  const preview = value as unknown as CreditReview;
  const manifest = decodeCreditManifest(preview.manifest);
  if (preview.creditNoteId !== row.creditNoteId || preview.invoiceId !== invoice || preview.submissionId !== row.submissionId ||
      preview.journalId !== row.journalId || !exactRevision(preview.journalRevision) || !hash.test(preview.digest) ||
      typeof preview.canPost !== 'boolean' || (preview.postingBlock !== null && !text(preview.postingBlock, 200)) ||
      !text(preview.reviewContextJson, 500000) || manifest.creditNoteId !== row.creditNoteId || manifest.invoiceId !== invoice ||
      manifest.creditNoteReference !== row.creditNoteReference || manifest.currency !== row.currency || manifest.totalCredit !== row.amount ||
      manifest.postingDate !== row.postingDate || manifest.reason !== row.reason) throw new Error('Invalid bound credit-note review preview');
  let context: Record<string, unknown>;
  try {
    const parsed: unknown = JSON.parse(preview.reviewContextJson);
    if (!object(parsed)) throw new Error('Invalid review context');
    context = parsed;
  } catch { throw new Error('Invalid credit-note review context JSON'); }
  const currentPreview = context['CurrentPreview'];
  const currentManifest = context['CurrentManifest'];
  const acceptedService = context['AcceptedService'];
  if (context['Version'] !== 'client-sales-credit-review-v1' || context['FirmId'] !== firm || context['ClientId'] !== client ||
      context['ActorId'] !== actor || context['SubmissionId'] !== row.submissionId || context['JournalId'] !== row.journalId ||
      context['JournalRevision'] !== preview.journalRevision || context['JournalStatus'] !== 'SUBMITTED' ||
      typeof context['ManifestHash'] !== 'string' || !hash.test(context['ManifestHash']) || typeof acceptedService !== 'boolean' ||
      (currentPreview !== null && (typeof currentPreview !== 'string' || !hash.test(currentPreview))) ||
      (currentManifest !== null && !object(currentManifest)) || context['PostingBlock'] !== preview.postingBlock)
    throw new Error('Credit-note review context does not match the current actor and submission');
  const canPost = acceptedService === true && preview.postingBlock === null && typeof currentPreview === 'string' && object(currentManifest);
  if (preview.canPost !== canPost) throw new Error('Credit-note posting eligibility does not match its review context');
  return { ...preview, manifest };
}

@Component({ selector: 'audit-sales-credit-note-workflow', imports: [FormsModule, MatButtonModule], template: `<section aria-label="Client sales credit notes">
  <h5>Sales credit notes</h5><p>Credit notes are separate untaxed client records. VAT and tax modules remain optional. Posting creates an unapplied customer credit; it does not issue a refund or settle cash.</p>
  <button matButton type="button" [disabled]="busy() || !!pending() || recoveryStorageBlocked()" (click)="refresh()">Refresh credit-note history</button>
  @if (error()) { <p role="alert">{{ error() }}</p> }
  @if (recoveryStorageBlocked()) { <p role="alert">Credit-note recovery storage could not be validated. New credit-note actions remain blocked until the original outcome can be reconciled.</p> }
  @if (pending(); as command) {
    <p role="status">Credit-note {{ command.kind.toLowerCase() }} outcome is unconfirmed. The original command is locked. Recover it before another action.</p>
    <p>Original request: {{ command.commandId }}</p>
    <button matButton type="button" [disabled]="busy()" (click)="recover()">Recover original command</button>
    @if (!command.body) { <p>The original financial request was not stored in this browser. Check its retained outcome; it cannot be reconstructed for retry after reload.</p> }
    @if (receipt()) { <button matButton type="button" [disabled]="busy()" (click)="acknowledgeOutcome()">Acknowledge confirmed credit-note outcome</button> }
    @if (retryAvailable() && command.body) {
      <label><input type="checkbox" [ngModel]="retryAssent()" (ngModelChange)="retryAssent.set($event)" /> I confirmed the actor-owned lookup found no outcome and want to retry this exact request.</label>
      <button matButton type="button" [disabled]="busy() || !retryAssent()" (click)="retryOriginal()">Retry unchanged request</button>
    }
  }
  @if (receipt(); as confirmed) { <p role="status">Original credit-note {{ confirmed.kind.toLowerCase() }} command confirmed: {{ confirmed.outcome }} · Request {{ confirmed.commandId }} · Submission {{ confirmed.submissionId }}</p> }
  @if (preview(); as p) { <p>Exact credit preview: {{ p.totalCredit }} {{ p.currency }} · Original {{ p.originalAmount }} · Previously credited {{ p.previouslyCredited }} · Remaining limit {{ p.remainingCreditLimit }}</p>
    <div class="table-scroll" role="region" tabindex="0" aria-label="Proposed sales credit journal lines"><table><caption>Proposed reversing client-ledger lines</caption><thead><tr><th scope="col">Original line</th><th scope="col">Account</th><th scope="col">Description</th><th scope="col">Debit</th><th scope="col">Credit</th></tr></thead><tbody>@for (line of p.lines; track line.lineNumber) { <tr><td>{{ line.originalLineNumber || 'Receivable' }}</td><td>{{ line.accountCode }} · {{ line.accountName }}</td><td>{{ line.description }}</td><td>{{ line.debit }}</td><td>{{ line.credit }}</td></tr> }</tbody></table></div>
    <p>Review line amounts, invoice, reason, date, source explanation and accounting effect before submission.</p>
    <label><input type="checkbox" [disabled]="busy() || !!pending() || recoveryStorageBlocked()" [ngModel]="assent()" (ngModelChange)="assent.set($event)" /> I reviewed this positive credit and its effect on the original client invoice.</label>
    <button matButton type="button" [disabled]="busy() || !!pending() || recoveryStorageBlocked() || !assent()" (click)="submit()">Submit credit note for independent review</button>
  }
  @if (lifecycle()?.makerId === userId() && !preview() && !pending() && !recoveryStorageBlocked()) {
    <form #form="ngForm" (ngSubmit)="form.valid && previewCredit()"><fieldset [disabled]="busy()"><legend>Prepare a credit against the posted invoice</legend>
      <label>Credit note reference <input name="reference" [(ngModel)]="reference" required maxlength="100" /></label>
      <label>Posting date <input name="postingDate" type="date" [(ngModel)]="postingDate" required /></label>
      <label>Commercial reason <textarea name="reason" [(ngModel)]="reason" required maxlength="2000"></textarea></label>
      <label>Source evidence or explanation <textarea name="sourceBasis" [(ngModel)]="sourceBasis" required maxlength="2000"></textarea></label>
      <fieldset><legend>Positive credit by original invoice line</legend>@for (line of lifecycle()?.sourceLines ?? []; track line.lineNumber) {
        <label>Line {{ line.lineNumber }} · {{ line.description }} · {{ line.accountCode }} · Original {{ line.amount }} {{ currency() }}
          <input [name]="'credit-' + line.lineNumber" inputmode="decimal" [ngModel]="amounts[line.lineNumber] ?? ''" (ngModelChange)="amounts[line.lineNumber]=$event" /></label>
      }</fieldset>
      <button matButton type="submit" [disabled]="busy() || !(lifecycle()?.sourceLines?.length)">Preview positive credit</button>
    </fieldset></form>
  }
  @for (row of rows(); track row.submissionId) {
    <article><h6>{{ row.creditNoteReference }} · {{ row.state }}</h6><p>{{ row.amount }} {{ row.currency }} · {{ row.reason }} · {{ row.postingDate }}</p>
      @if (row.unappliedCustomerCredit) { <p>Posted as an unapplied customer credit. Allocate it to an eligible open receivable below when approved.</p> }
      @if (row.state === 'SUBMITTED' && row.makerId !== userId()) {
        <button matButton type="button" [disabled]="busy() || !!pending() || recoveryStorageBlocked()" (click)="previewReview(row)">Review credit note</button>
        @if (activeReview()?.submissionId === row.submissionId) { <p>Submitted credit {{ row.amount }} {{ row.currency }} · {{ activeReview()?.canPost ? 'Ready for review' : activeReview()?.postingBlock }}</p>
          <p>Original invoice {{ activeReview()?.invoiceId }} · Untaxed treatment {{ activeReview()?.manifest?.originalTaxTreatment }} · Source: {{ activeReview()?.manifest?.sourceBasis }}</p>
          <div class="table-scroll" role="region" tabindex="0" aria-label="Reviewed sales credit journal lines"><table><caption>Credit note journal lines</caption><thead><tr><th scope="col">Original line</th><th scope="col">Account</th><th scope="col">Debit</th><th scope="col">Credit</th></tr></thead><tbody>@for (line of activeReview()?.manifest?.lines ?? []; track line.lineNumber) { <tr><td>{{ line.originalLineNumber || 'Receivable' }}</td><td>{{ line.accountCode }} · {{ line.accountName }}</td><td>{{ line.debit }}</td><td>{{ line.credit }}</td></tr> }</tbody></table></div>
          <label>Independent review reason <textarea [disabled]="busy() || !!pending() || recoveryStorageBlocked()" [(ngModel)]="reviewReason" maxlength="2000"></textarea></label>
          <button matButton type="button" [disabled]="busy() || !!pending() || recoveryStorageBlocked() || !reviewReason.trim() || !activeReview()?.canPost" (click)="review(row, 'APPROVE')">Approve and post credit</button>
          <button matButton type="button" [disabled]="busy() || !!pending() || recoveryStorageBlocked() || !reviewReason.trim()" (click)="review(row, 'RETURN')">Return credit note</button>
        }
      }
      @if (row.decision) { <p>Decision {{ row.decision }} · {{ row.decisionReason }}</p> }
    </article>
  }
</section>` })
export class SalesCreditNoteWorkflow {
  readonly clientId = input.required<string>(); readonly invoiceId = input.required<string>(); readonly lifecycle = input.required<SalesInvoiceLifecycle | null>();
  private readonly http = inject(HttpClient); private readonly session = inject(SessionService);
  readonly busy = signal(false); readonly error = signal(''); readonly preview = signal<CreditPreview | null>(null); readonly rows = signal<CreditRow[]>([]);
  readonly activeReview = signal<CreditReview | null>(null); readonly assent = signal(false);
  readonly pending = signal<PendingCreditCommand | null>(null); readonly retryAvailable = signal(false); readonly retryAssent = signal(false); readonly receipt = signal<CreditCommandReceipt | null>(null);
  readonly recoveryStorageBlocked = signal(false);
  readonly userId = () => this.session.current()?.userId ?? ''; readonly currency = () => this.lifecycle()?.currency ?? '';
  reference = ''; reason = ''; sourceBasis = ''; postingDate = new Date().toISOString().slice(0, 10); reviewReason = ''; amounts: Record<number, string> = {};
  private body: Record<string, unknown> | null = null;
  private operationVersion = 0; private operation?: Subscription;
  constructor() { effect(() => { this.clientId(); this.invoiceId(); this.session.invalidation(); this.session.current();
    untracked(() => { this.operation?.unsubscribe(); ++this.operationVersion; this.busy.set(false); this.pending.set(null); this.retryAvailable.set(false); this.retryAssent.set(false); this.receipt.set(null); this.preview.set(null); this.body = null; this.activeReview.set(null); this.rows.set([]); this.assent.set(false); this.reference = ''; this.reason = ''; this.sourceBasis = ''; this.reviewReason = ''; this.amounts = {}; this.restoreRecovery(); }); });
    effect(() => { const lifecycle = this.lifecycle(); untracked(() => { if (lifecycle?.posted) this.refresh(); else this.rows.set([]); }); });
    inject(DestroyRef).onDestroy(() => this.operation?.unsubscribe()); }
  private base(): string { return `/api/ui/accounting/clients/${this.clientId()}/sales-invoices/${this.invoiceId()}/credit-notes`; }
  private contextKey(): string { const actor = this.session.current(); return [actor?.firmId, actor?.userId, actor?.generation, this.session.invalidation(), this.clientId(), this.invoiceId()].join(':'); }
  private valid(p: PendingCreditCommand, generation: number, request: number): boolean { return p.firm === this.session.current()?.firmId && p.client === this.clientId() && p.invoice === this.invoiceId() && p.actor === this.userId() && generation === this.session.invalidation() && request === this.operationVersion; }
  private restoreRecovery(): void {
    this.recoveryStorageBlocked.set(false); this.error.set('');
    const firm = this.session.current()?.firmId ?? '', client = this.clientId(), invoice = this.invoiceId(), actor = this.userId();
    if (![firm, client, invoice, actor].every(uuid)) return;
    try {
      const raw = globalThis.sessionStorage?.getItem(creditRecoveryKey(firm, client, invoice, actor));
      if (!raw) return;
      const reference = decodeCreditRecoveryReference(JSON.parse(raw), firm, client, invoice, actor);
      this.pending.set({ ...reference, body: null }); this.recover();
    } catch { this.recoveryStorageBlocked.set(true); this.error.set('The original credit-note recovery reference is unavailable or invalid. Reconcile it before starting another command.'); }
  }
  private retainRecovery(pending: PendingCreditCommand): boolean {
    const { body: _body, ...reference } = pending;
    try {
      decodeCreditRecoveryReference(reference, pending.firm, pending.client, pending.invoice, pending.actor);
      const storage = globalThis.sessionStorage, serialized = JSON.stringify(reference);
      if (!storage) throw new Error('Recovery storage unavailable');
      const key = creditRecoveryKey(pending.firm, pending.client, pending.invoice, pending.actor);
      storage.setItem(key, serialized);
      if (storage.getItem(key) !== serialized) throw new Error('Recovery reference was not retained');
    } catch { this.recoveryStorageBlocked.set(true); this.error.set('The browser could not retain a safe recovery reference, so the credit-note command was not sent.'); return false; }
    this.pending.set(pending); this.receipt.set(null); return true;
  }
  private clearRecovery(pending: PendingCreditCommand): boolean {
    try {
      const storage = globalThis.sessionStorage;
      if (!storage) throw new Error('Recovery storage unavailable');
      const key = creditRecoveryKey(pending.firm, pending.client, pending.invoice, pending.actor);
      storage.removeItem(key);
      if (storage.getItem(key) !== null) throw new Error('Recovery reference was not cleared');
      return true;
    } catch { this.error.set('The matching outcome is retained, but the browser could not clear its recovery fence. Check and acknowledge it again.'); return false; }
  }
  refresh(): void {
    if (this.busy() || this.pending() || this.recoveryStorageBlocked() || !this.lifecycle()?.posted) return;
    const request = ++this.operationVersion; this.busy.set(true);
    this.operation = this.http.get<unknown>(this.base()).pipe(timeout(15000)).subscribe({
      next: value => {
        if (request !== this.operationVersion) return;
        try { this.rows.set(decodeSalesCreditHistory(value, this.invoiceId(), this.currency())); this.activeReview.set(null); this.error.set(''); }
        catch { this.rows.set([]); this.activeReview.set(null); this.error.set('Credit-note history could not be validated.'); }
        this.busy.set(false);
      },
      error: () => { if (request !== this.operationVersion) return; this.rows.set([]); this.activeReview.set(null); this.busy.set(false); this.error.set('Credit-note history could not be refreshed.'); }
    });
  }
  private request(): CreditRequest | null {
    const lifecycle = this.lifecycle(); if (!lifecycle?.posted || !this.reference.trim() || !this.reason.trim() || !this.sourceBasis.trim() || !dateOnly(this.postingDate)) return null;
    const entered = lifecycle.sourceLines.map(line => ({ originalLineNumber: line.lineNumber, amount: (this.amounts[line.lineNumber] ?? '').trim() })).filter(line => line.amount !== '');
    if (!entered.length || entered.length > 99 || new Set(entered.map(line => line.originalLineNumber)).size !== entered.length ||
        entered.some(line => !Number.isSafeInteger(line.originalLineNumber) || line.originalLineNumber < 1 || !money(line.amount) || minor(line.amount) <= 0n)) return null;
    const lines = entered;
    return { creditNoteId: crypto.randomUUID(), creditNoteReference: this.reference.trim(), periodId: lifecycle.periodId,
      postingDate: this.postingDate, reason: this.reason.trim(), sourceReceiptId: null, sourceBasis: this.sourceBasis.trim(), lines };
  }
  previewCredit(): void { if (this.busy() || this.pending() || this.recoveryStorageBlocked()) return; const credit = this.request(); if (!credit) { this.error.set('Enter a positive exact amount for at least one original line.'); return; }
    const context = this.contextKey(), request = ++this.operationVersion;
    this.busy.set(true); this.error.set(''); this.body = credit as unknown as Record<string, unknown>;
    this.operation = this.http.post<unknown>(`${this.base()}/preview`, { ...credit, previewDigest: '', reviewed: false }).pipe(timeout(20000)).subscribe({
      next: value => {
        if (context !== this.contextKey() || request !== this.operationVersion) return;
        try { this.preview.set(decodeSalesCreditPreview(value, this.invoiceId(), this.currency(), credit)); this.assent.set(false); this.error.set(''); }
        catch { this.preview.set(null); this.body = null; this.assent.set(false); this.error.set('Credit preview could not be validated against the exact invoice request. Refresh invoice and history before trying again.'); }
        this.busy.set(false);
      },
      error: () => { if (context !== this.contextKey() || request !== this.operationVersion) return; this.busy.set(false); this.preview.set(null); this.assent.set(false); this.error.set('Credit preview failed or timed out. Refresh invoice and history before trying again.'); this.body = null; }
    }); }
  submit(): void { const p = this.preview(), credit = this.body; if (!p || !credit || this.busy() || this.pending() || this.recoveryStorageBlocked() || !this.assent() || p.creditNoteId !== credit['creditNoteId'] || p.invoiceId !== this.invoiceId()) return;
    const body = { commandId: crypto.randomUUID(), ...credit, previewDigest: p.digest, reviewed: true };
    if (this.retainRecovery({ version: 1, firm: this.session.current()?.firmId ?? '', client: this.clientId(), invoice: this.invoiceId(), creditNoteId: p.creditNoteId, submissionId: null, actor: this.userId(), commandId: body.commandId, kind: 'SUBMIT', outcome: 'SUBMITTED', previewDigest: p.digest, body })) this.sendPending(true); }
  previewReview(row: CreditRow): void {
    if (this.busy() || this.pending() || this.recoveryStorageBlocked()) return;
    const context = this.contextKey(), request = ++this.operationVersion; this.busy.set(true);
    this.operation = this.http.get<unknown>(`/api/ui/accounting/clients/${this.clientId()}/sales-credit-note-submissions/${row.submissionId}/preview`).pipe(timeout(15000)).subscribe({
      next: value => {
        if (context !== this.contextKey() || request !== this.operationVersion) return;
        try { this.activeReview.set(decodeSalesCreditReviewPreview(value, row, this.invoiceId(), this.session.current()?.firmId ?? '', this.clientId(), this.userId())); this.reviewReason = ''; this.error.set(''); }
        catch { this.activeReview.set(null); this.reviewReason = ''; this.error.set('Submitted credit-note review could not be validated against the current actor and submission.'); }
        this.busy.set(false);
      },
      error: () => { if (context !== this.contextKey() || request !== this.operationVersion) return; this.activeReview.set(null); this.busy.set(false); this.error.set('Submitted credit-note review is unavailable.'); }
    });
  }
  review(row: CreditRow, decision: 'APPROVE' | 'RETURN'): void { const p = this.activeReview(); if (!p || this.busy() || this.pending() || this.recoveryStorageBlocked() || !this.reviewReason.trim() || p.submissionId !== row.submissionId || p.creditNoteId !== row.creditNoteId || p.invoiceId !== this.invoiceId() || decision === 'APPROVE' && !p.canPost) return;
    const body = { commandId: crypto.randomUUID(), submissionId: row.submissionId, decision, reason: this.reviewReason.trim(), previewDigest: p.digest, reviewed: true };
    if (this.retainRecovery({ version: 1, firm: this.session.current()?.firmId ?? '', client: this.clientId(), invoice: this.invoiceId(), creditNoteId: row.creditNoteId, submissionId: row.submissionId, actor: this.userId(), commandId: body.commandId, kind: 'REVIEW', outcome: decision === 'APPROVE' ? 'POSTED' : 'RETURNED', previewDigest: p.digest, body })) this.sendPending(true); }
  private sendPending(initial = false): void { const p = this.pending(); if (!p || !p.body || this.busy() || p.firm !== this.session.current()?.firmId || p.client !== this.clientId() || p.invoice !== this.invoiceId() || p.actor !== this.userId() || !initial && (!this.retryAvailable() || !this.retryAssent())) return;
    const generation = this.session.invalidation(), request = ++this.operationVersion; this.busy.set(true); this.retryAvailable.set(false); this.retryAssent.set(false); this.assent.set(false); this.error.set('');
    const path = p.kind === 'SUBMIT' ? `/sales-invoices/${p.invoice}/credit-notes` : '/sales-credit-note-reviews';
    this.operation = this.http.post<unknown>(`/api/ui/accounting/clients/${p.client}${path}`, p.body).pipe(timeout(20000)).subscribe({
      next: value => this.accept(value, p, generation, request),
      error: e => { if (!this.valid(p, generation, request)) return; this.busy.set(false); if (e.status === 401) this.session.clear();
        if ((e.status === 400 || e.status === 403) && this.clearRecovery(p)) { this.pending.set(null); this.retryAvailable.set(false); this.error.set('Credit-note command was refused. Refresh history and review current authority and source context.'); }
        else this.error.set('Credit-note command outcome is unconfirmed. Recover the original request before another action.'); }
    }); }
  recover(): void { const p = this.pending(); if (!p || this.busy() || p.firm !== this.session.current()?.firmId || p.client !== this.clientId() || p.invoice !== this.invoiceId() || p.actor !== this.userId()) return;
    const generation = this.session.invalidation(), request = ++this.operationVersion; this.busy.set(true); this.retryAvailable.set(false); this.retryAssent.set(false);
    this.operation = this.http.get<unknown>(`/api/ui/accounting/clients/${p.client}/sales-credit-note-requests/${p.commandId}`, { params: { kind: p.kind } }).pipe(timeout(15000)).subscribe({
      next: value => this.accept(value, p, generation, request, true), error: e => { if (!this.valid(p, generation, request)) return; this.busy.set(false); if (e.status === 401) this.session.clear();
        if (e.status === 404) { this.retryAvailable.set(!!p.body); this.error.set(p.body ? 'No original outcome is recorded yet. The command remains unresolved; explicitly retry only the unchanged request.' : 'No original outcome is recorded yet. The recovery fence remains; the original financial request is unavailable for retry after reload.'); }
        else this.error.set('Recovery unavailable. The original command remains locked; do not submit a replacement.'); }
    }); }
  retryOriginal(): void { this.sendPending(); }
  acknowledgeOutcome(): void { const p = this.pending(), receipt = this.receipt(); if (!p || !receipt || p.firm !== this.session.current()?.firmId || p.client !== this.clientId() || p.invoice !== this.invoiceId() || p.actor !== this.userId() || this.busy()) return;
    try { decodeCreditReceipt(receipt, p); } catch { return; }
    if (!this.clearRecovery(p)) return;
    this.pending.set(null); this.retryAvailable.set(false); this.retryAssent.set(false); this.preview.set(null); this.body = null; this.activeReview.set(null); this.error.set(''); this.refresh();
  }
  private accept(value: unknown, p: PendingCreditCommand, generation: number, request: number, fromLookup = false): void { if (!this.valid(p, generation, request)) return; this.busy.set(false);
    try { const r = decodeCreditReceipt(value, p); this.receipt.set(r); this.retryAvailable.set(false); this.retryAssent.set(false); this.error.set(''); if (!fromLookup) this.acknowledgeOutcome(); }
    catch { this.error.set('Credit-note response did not match the original command. Recover it before another action.'); } }
}
function decodeCreditReceipt(value: unknown, pending: PendingCreditCommand): CreditCommandReceipt {
  if (!object(value)) throw new Error('Missing credit-note receipt'); const r = value as unknown as CreditCommandReceipt;
  if (r.commandId !== pending.commandId || r.creditNoteId !== pending.creditNoteId || r.invoiceId !== pending.invoice || r.actorUserId !== pending.actor || r.kind !== pending.kind || r.outcome !== pending.outcome ||
      r.submissionId !== (pending.kind === 'REVIEW' ? pending.submissionId : r.submissionId) || !uuid(r.submissionId) || typeof r.intentHash !== 'string' || !hash.test(r.intentHash) ||
      (pending.kind === 'REVIEW' ? !uuid(r.decisionId) : r.decisionId !== null)) throw new Error('Credit-note receipt does not match original intent');
  return r;
}
export function decodeInvoiceSubmissionPreview(value: unknown, invoice: string, expectedRevision: string): SubmissionPreview {
  if (!object(value)) throw new Error('Missing submission preview');
  const p = value as unknown as SubmissionPreview;
  const m = decodeManifest(p.manifest);
  if (p.invoiceId !== invoice || !uuid(p.draftId) || p.draftId !== m.draftId || p.draftRevision !== expectedRevision || !exactRevision(p.draftRevision) || p.submissionId !== null ||
      typeof p.currency !== 'string' || !/^[A-Z]{3}$/.test(p.currency) || !money(p.gross) || minor(p.gross) !== minor(m.lines[0].debit) || typeof p.digest !== 'string' || !hash.test(p.digest)) throw new Error('Invalid exact invoice preview');
  return p;
}
export function decodeInvoiceReviewPreview(value: unknown, lifecycle: SalesInvoiceLifecycle): ReviewPreview {
  if (!object(value)) throw new Error('Missing review preview');
  const p = value as unknown as ReviewPreview;
  decodeManifest(p.manifest);
  if (p.invoiceId !== lifecycle.invoiceId || p.submissionId !== lifecycle.submissionId || p.journalId !== lifecycle.journalId || p.journalRevision !== lifecycle.journalRevision ||
      typeof p.digest !== 'string' || !hash.test(p.digest) || typeof p.canPost !== 'boolean' || (p.postingBlock !== null && !text(p.postingBlock)) || !text(p.reviewContextJson, 500000) ||
      JSON.stringify(p.manifest) !== JSON.stringify(lifecycle.manifest)) throw new Error('Invalid bound invoice review');
  return p;
}
function decodeReceipt(value: unknown, pending: Pending): Receipt {
  if (!object(value)) throw new Error('Missing receipt');
  const r = value as unknown as Receipt;
  const outcome = pending.kind === 'SUBMIT' ? 'SUBMITTED' : pending.body['decision'] === 'APPROVE' ? 'POSTED' : 'RETURNED';
  if (r.commandId !== pending.body['commandId'] || r.invoiceId !== pending.invoice || r.actorUserId !== pending.actor || r.kind !== pending.kind || r.outcome !== outcome ||
      !uuid(r.submissionId) || typeof r.intentHash !== 'string' || !hash.test(r.intentHash) ||
      (pending.kind === 'REVIEW' ? r.submissionId !== pending.body['submissionId'] || !uuid(r.decisionId) : r.decisionId !== null)) throw new Error('Receipt does not match original intent');
  return r;
}

@Component({ selector: 'audit-sales-invoice-workflow', imports: [FormsModule, MatButtonModule, SalesCreditNoteWorkflow], template: `<section aria-label="Client sales invoice workflow">
  <h4>Invoice accounting lifecycle</h4>
  <button matButton type="button" [disabled]="busy() || !!pending()" (click)="refresh()">Refresh invoice lifecycle</button>
  @if (error()) { <p role="alert">{{ error() }}</p> }
  @if (pending(); as p) {
    <p role="status">{{ p.kind === 'SUBMIT' ? 'Submission' : 'Review' }} outcome is unconfirmed. The original request is locked. Recover it before another action.</p>
    <p>Original request: {{ p.body['commandId'] }}</p>
    <button matButton type="button" [disabled]="busy()" (click)="recover()">Recover original invoice command</button>
    @if (retry()) { <label><input type="checkbox" [ngModel]="retryAssent()" (ngModelChange)="retryAssent.set($event)" /> I reviewed the confirmed absence and will retry this unchanged request.</label><button matButton type="button" [disabled]="busy() || !retryAssent()" (click)="sendPending()">Retry original invoice command</button> }
  }
  @if (receipt(); as r) { <p role="status">Original {{ r.kind }} command confirmed: {{ r.outcome }}. Request {{ r.commandId }} · Submission {{ r.submissionId }}</p> }
  @if (lifecycle(); as w) {
    <p>Client {{ w.clientId }} · Invoice {{ w.invoiceId }} · Current preparation revision {{ w.draftRevision }}</p>
    <p>Accounting state: {{ w.state }} · Posted: {{ w.posted ? 'Yes' : 'No' }} · Issued: No · Delivery: NOT_REQUESTED</p>
    <p>Posting does not issue an invoice document or deliver it. Document issuance and delivery are unavailable in this slice.</p>
    @if (!w.bookkeepingActive) { <p role="status">Bookkeeping service is inactive. Authorized history remains available.</p> }
    @if (w.journalId) { <p>Client journal {{ w.journalId }} · Revision {{ w.journalRevision }} · Submission {{ w.submissionId }}</p> }
    @if (w.decision) { <p>Retained decision: {{ w.decision }} · {{ w.decisionReason }}</p> }
    @if (w.posted) { <p>Original receivable open amount: {{ w.openAmount }} · Due {{ w.dueDate }}. No settlement or allocation workflow is available here.</p> }
    @if (w.posted) { <audit-sales-credit-note-workflow [clientId]="w.clientId" [invoiceId]="w.invoiceId" [lifecycle]="w" /> }
    @if (w.canSubmit && w.makerId === userId()) {
      <form #form="ngForm" (ngSubmit)="form.valid && previewSubmission()"><fieldset [disabled]="busy() || !!pending()"><legend>Prepare exact submission preview</legend>
        <label>Approved receivables role ID <input name="arRole" [(ngModel)]="receivableRoleId" (ngModelChange)="changed()" required [pattern]="guidPattern.source" maxlength="36" /></label>
        <p>Select the identity of an independently approved AR role from Client posting account roles. The server checks its client, chart and effective dates.</p>
        <label>Optional no-tax context <textarea name="noTaxReason" [(ngModel)]="noTaxReason" (ngModelChange)="changed()" maxlength="2000"></textarea></label>
        <p>The untaxed preparation path does not require the optional tax module. A tax profile can be enabled and independently reviewed when required.</p>
        <label>Source receipt ID (optional) <input name="sourceReceipt" [(ngModel)]="sourceReceiptId" (ngModelChange)="changed()" [pattern]="guidPattern.source" maxlength="36" /></label>
        <label>Source basis or explanation <textarea name="sourceBasis" [(ngModel)]="sourceBasis" (ngModelChange)="changed()" [required]="!sourceReceiptId.trim()" maxlength="2000"></textarea></label>
        <p>A receipt preserves source identity. It does not prove external storage or that attachment bytes are included. An explanation is retained for independent review.</p>
        <button matButton type="submit" [disabled]="form.invalid || busy() || !!pending()">Preview invoice submission</button>
      </fieldset></form>
    }
    @if (submissionPreview(); as p) {
      <p>Previewed preparation revision {{ p.draftRevision }} · {{ p.gross }} {{ p.currency }}</p>
      <label><input type="checkbox" [disabled]="busy() || !!pending()" [ngModel]="submitAssent()" (ngModelChange)="submitAssent.set($event)" /> I checked this client, exact preparation revision, receivables role, no-tax reason, source basis and proposed client-ledger lines.</label>
      <button matButton type="button" [disabled]="busy() || !!pending() || !submitAssent() || !w.canSubmit || w.makerId !== userId()" (click)="submit()">Submit invoice for independent review</button>
    }
    @if (w.state === 'RETURNED' && w.canRevise) { <p>Prepare a new revision before resubmission. The returned submission and journal snapshot remain retained.</p> }
    @if (w.canReview && w.makerId !== userId()) {
      <button matButton type="button" [disabled]="busy() || !!pending()" (click)="previewReview()">Preview submitted invoice review</button>
      @if (reviewPreview(); as p) {
        @if (!p.canPost) { <p role="alert">Posting is blocked: {{ p.postingBlock || 'Current posting context is not eligible' }}. A retained return decision may still be available.</p> }
        <form #reviewForm="ngForm" (ngSubmit)="reviewForm.valid && review()"><fieldset [disabled]="busy() || !!pending()"><legend>Independent accounting decision</legend>
          <label>Invoice review decision <select aria-label="Invoice review decision" name="decision" [(ngModel)]="decision" (ngModelChange)="reviewAssent.set(false)" required><option value="">Choose decision</option><option value="APPROVE" [disabled]="!p.canPost">Approve and post to client ledger</option><option value="RETURN">Return for a new preparation revision</option></select></label>
          <label>Invoice review reason <textarea name="reviewReason" [(ngModel)]="reviewReason" (ngModelChange)="reviewAssent.set(false)" required maxlength="2000"></textarea></label>
          <label><input type="checkbox" name="reviewAssent" [ngModel]="reviewAssent()" (ngModelChange)="reviewAssent.set($event)" /> I independently reviewed this submitted revision, source basis, no-tax reason and exact client-ledger effect. Approval commits the accounting posting and receivable open item.</label>
          <button matButton type="submit" [disabled]="reviewForm.invalid || !reviewAssent() || busy() || !!pending() || decision === 'APPROVE' && !p.canPost">Record independent invoice decision</button>
        </fieldset></form>
      }
    }
    @if (displayManifest(); as m) {
      <details open><summary>{{ submissionPreview() || reviewPreview() ? 'Server-previewed' : 'Retained submitted' }} accounting effect</summary>
        <p>Optional no-tax context: {{ m.noTaxReason || 'None recorded; the tax module is not enabled for this posting' }}</p><p>Source receipt: {{ m.sourceReceiptId || 'None selected' }} · Source basis: {{ m.sourceBasis || 'Receipt identity selected' }}</p>
        <p>Accepted mandate {{ m.mandateId }} · Generation {{ m.mandateGeneration }} · Profile revision {{ m.profileRevision }}</p>
        <div class="table-scroll" role="region" tabindex="0" aria-label="Sales invoice client-ledger lines"><table><caption>Exact proposed or retained client-ledger lines</caption><thead><tr><th scope="col">Account</th><th scope="col">Description</th><th scope="col">Debit</th><th scope="col">Credit</th></tr></thead><tbody>@for (l of m.lines; track l.lineNumber) { <tr><td>{{ l.accountCode }} · {{ l.accountName }}</td><td>{{ l.description }}</td><td>{{ l.debit }}</td><td>{{ l.credit }}</td></tr> }</tbody></table></div>
      </details>
    }
  }
</section>` })
export class SalesInvoiceWorkflow {
  readonly clientId = input.required<string>(); readonly invoiceId = input.required<string>(); readonly preparationRevision = input('');
  readonly lifecycleChange = output<SalesInvoiceLifecycle | null>(); readonly guidPattern = guidPattern;
  private readonly http = inject(HttpClient); private readonly session = inject(SessionService);
  readonly lifecycle = signal<SalesInvoiceLifecycle | null>(null); readonly submissionPreview = signal<SubmissionPreview | null>(null); readonly reviewPreview = signal<ReviewPreview | null>(null);
  readonly receipt = signal<Receipt | null>(null); readonly pending = signal<Pending | null>(null); readonly busy = signal(false); readonly error = signal('');
  readonly submitAssent = signal(false); readonly reviewAssent = signal(false); readonly retryAssent = signal(false); readonly retry = signal(false);
  readonly userId = () => this.session.current()?.userId ?? '';
  receivableRoleId = ''; noTaxReason = ''; sourceReceiptId = ''; sourceBasis = ''; decision = ''; reviewReason = '';
  private request = 0; private operation?: Subscription; private previewBody: Record<string, unknown> | null = null;
  private readonly context = effect(() => {
    this.clientId(); this.invoiceId(); this.preparationRevision(); this.session.invalidation(); this.session.current();
    untracked(() => { this.operation?.unsubscribe(); ++this.request; this.busy.set(false); this.pending.set(null); this.receipt.set(null); this.setLifecycle(null); this.clearPreviews();
      this.receivableRoleId = ''; this.noTaxReason = ''; this.sourceReceiptId = ''; this.sourceBasis = ''; this.decision = ''; this.reviewReason = ''; this.error.set(''); this.retry.set(false); this.retryAssent.set(false); this.refresh(); });
  });
  constructor() { inject(DestroyRef).onDestroy(() => this.operation?.unsubscribe()); }
  displayManifest(): Manifest | null { return this.submissionPreview()?.manifest ?? this.reviewPreview()?.manifest ?? this.lifecycle()?.manifest ?? null; }
  private setLifecycle(value: SalesInvoiceLifecycle | null): void { this.lifecycle.set(value); this.lifecycleChange.emit(value); }
  private clearPreviews(): void { this.submissionPreview.set(null); this.reviewPreview.set(null); this.previewBody = null; this.submitAssent.set(false); this.reviewAssent.set(false); }
  changed(): void { if (!this.pending()) this.clearPreviews(); }
  private valid(client: string, invoice: string, actor: string, generation: number, request: number): boolean { return client === this.clientId() && invoice === this.invoiceId() && actor === this.userId() && generation === this.session.invalidation() && request === this.request; }
  private base(client = this.clientId()): string { return `/api/ui/accounting/clients/${client}`; }
  refresh(): void {
    if (this.busy() || this.pending() || !uuid(this.clientId()) || !uuid(this.invoiceId()) || !uuid(this.userId())) return;
    const client = this.clientId(), invoice = this.invoiceId(), actor = this.userId(), generation = this.session.invalidation(), request = ++this.request;
    this.busy.set(true); this.clearPreviews(); this.setLifecycle(null); this.error.set('');
    this.operation = this.http.get<unknown>(`${this.base(client)}/sales-invoices/${invoice}/lifecycle`).pipe(timeout(15000)).subscribe({
      next: value => { if (!this.valid(client, invoice, actor, generation, request)) return; this.busy.set(false); try { this.setLifecycle(decodeInvoiceLifecycle(value, client, invoice)); } catch { this.error.set('Invoice lifecycle could not be validated. Refresh before acting.'); } },
      error: e => this.failure(e, client, invoice, actor, generation, request, 'Invoice lifecycle unavailable. Refresh before acting.')
    });
  }
  previewSubmission(): void {
    const w = this.lifecycle();
    if (this.busy() || this.pending() || !w?.canSubmit || w.makerId !== this.userId() || !uuid(this.receivableRoleId.trim()) || this.noTaxReason.length > 2000 || (this.sourceReceiptId.trim() ? !uuid(this.sourceReceiptId.trim()) : !this.sourceBasis.trim())) return;
    const client = this.clientId(), invoice = this.invoiceId(), actor = this.userId(), generation = this.session.invalidation(), request = ++this.request;
    const body = { commandId: crypto.randomUUID(), expectedDraftRevision: w.draftRevision, receivableRoleId: this.receivableRoleId.trim(), noTaxReason: this.noTaxReason.trim(), sourceReceiptId: this.sourceReceiptId.trim() || null, sourceBasis: this.sourceBasis.trim(), previewDigest: '', reviewed: false };
    this.busy.set(true); this.clearPreviews(); this.error.set('');
    this.operation = this.http.post<unknown>(`${this.base(client)}/sales-invoices/${invoice}/preview`, body).pipe(timeout(15000)).subscribe({
      next: value => { if (!this.valid(client, invoice, actor, generation, request)) return; this.busy.set(false); try { const p = decodeInvoiceSubmissionPreview(value, invoice, w.draftRevision); if (p.manifest.receivableRoleId !== body.receivableRoleId || p.manifest.noTaxReason !== body.noTaxReason || p.manifest.sourceReceiptId !== body.sourceReceiptId || p.manifest.sourceBasis !== body.sourceBasis) throw new Error('Changed preview intent'); this.submissionPreview.set(p); this.previewBody = { ...body, previewDigest: p.digest, reviewed: true }; } catch { this.error.set('Submission preview did not match this exact intent.'); } },
      error: e => this.failure(e, client, invoice, actor, generation, request, 'Submission preview refused. Check current service, revision, period, approved AR role and source basis.')
    });
  }
  submit(): void {
    const w = this.lifecycle(), p = this.submissionPreview();
    if (this.busy() || this.pending() || !w?.canSubmit || w.makerId !== this.userId() || !this.submitAssent() || !p || !this.previewBody || p.draftRevision !== w.draftRevision) return;
    this.pending.set({ client: this.clientId(), invoice: this.invoiceId(), actor: this.userId(), kind: 'SUBMIT', body: { ...this.previewBody } }); this.sendPending(true);
  }
  previewReview(): void {
    const w = this.lifecycle();
    if (this.busy() || this.pending() || !w?.canReview || w.makerId === this.userId() || !uuid(w.submissionId)) return;
    const client = this.clientId(), invoice = this.invoiceId(), actor = this.userId(), generation = this.session.invalidation(), request = ++this.request;
    this.busy.set(true); this.clearPreviews(); this.error.set(''); this.decision = ''; this.reviewReason = '';
    this.operation = this.http.get<unknown>(`${this.base(client)}/sales-invoice-submissions/${w.submissionId}/preview`).pipe(timeout(15000)).subscribe({
      next: value => { if (!this.valid(client, invoice, actor, generation, request)) return; this.busy.set(false); try { this.reviewPreview.set(decodeInvoiceReviewPreview(value, w)); } catch { this.error.set('Review preview did not match this exact submitted revision. Refresh the lifecycle.'); } },
      error: e => this.failure(e, client, invoice, actor, generation, request, 'Submitted review context unavailable. Refresh the lifecycle.')
    });
  }
  review(): void {
    const w = this.lifecycle(), p = this.reviewPreview();
    if (this.busy() || this.pending() || !w?.canReview || w.makerId === this.userId() || !p || !this.reviewAssent() || !['APPROVE', 'RETURN'].includes(this.decision) || !this.reviewReason.trim() || this.decision === 'APPROVE' && !p.canPost) return;
    this.pending.set({ client: this.clientId(), invoice: this.invoiceId(), actor: this.userId(), kind: 'REVIEW', body: { commandId: crypto.randomUUID(), submissionId: p.submissionId, decision: this.decision, reason: this.reviewReason.trim(), previewDigest: p.digest, reviewed: true } }); this.sendPending(true);
  }
  sendPending(initial = false): void {
    const p = this.pending();
    if (!p || this.busy() || p.client !== this.clientId() || p.invoice !== this.invoiceId() || p.actor !== this.userId() || !initial && (!this.retry() || !this.retryAssent())) return;
    const generation = this.session.invalidation(), request = ++this.request;
    this.busy.set(true); this.retry.set(false); this.retryAssent.set(false); this.submitAssent.set(false); this.reviewAssent.set(false); this.error.set('');
    const path = p.kind === 'SUBMIT' ? `/sales-invoices/${p.invoice}/submit` : '/sales-invoice-reviews';
    this.operation = this.http.post<unknown>(this.base(p.client) + path, p.body).pipe(timeout(15000)).subscribe({
      next: value => this.accept(value, p, generation, request),
      error: e => { if (!this.valid(p.client, p.invoice, p.actor, generation, request)) return; this.busy.set(false); if (e.status === 400 || e.status === 403) { this.pending.set(null); this.clearPreviews(); this.setLifecycle(null); this.error.set('Invoice command refused. Refresh the lifecycle and review current authority, revision and source context.'); } else this.error.set('Invoice command outcome is unconfirmed. Recover the original request.'); if (e.status === 401) this.session.clear(); }
    });
  }
  recover(): void {
    const p = this.pending(); if (!p || this.busy() || p.client !== this.clientId() || p.invoice !== this.invoiceId() || p.actor !== this.userId()) return;
    const generation = this.session.invalidation(), request = ++this.request; this.busy.set(true); this.retry.set(false); this.retryAssent.set(false);
    this.operation = this.http.get<unknown>(`${this.base(p.client)}/sales-invoice-requests/${p.body['commandId']}`, { params: { kind: p.kind } }).pipe(timeout(15000)).subscribe({
      next: value => this.accept(value, p, generation, request),
      error: e => { if (!this.valid(p.client, p.invoice, p.actor, generation, request)) return; this.busy.set(false); if (e.status === 404) { this.retry.set(true); this.error.set('No original command outcome was found. Explicitly review and retry the unchanged request if appropriate.'); } else this.error.set('Recovery unavailable. The original command remains locked.'); if (e.status === 401) this.session.clear(); }
    });
  }
  private accept(value: unknown, p: Pending, generation: number, request: number): void {
    if (!this.valid(p.client, p.invoice, p.actor, generation, request)) return;
    this.busy.set(false);
    try { this.receipt.set(decodeReceipt(value, p)); this.pending.set(null); this.retry.set(false); this.retryAssent.set(false); this.clearPreviews(); this.refresh(); }
    catch { this.error.set('Invoice response did not match the original command. Recover it before another action.'); }
  }
  private failure(e: { status: number }, client: string, invoice: string, actor: string, generation: number, request: number, message: string): void {
    if (!this.valid(client, invoice, actor, generation, request)) return;
    this.busy.set(false); this.error.set(message); if (e.status === 401) this.session.clear();
  }
}
