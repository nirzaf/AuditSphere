import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { SessionService } from '../../core/session';
import { CommercialDocuments, decodeDocuments } from './documents';
const id = 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa';
const artifact = {
  id,
  quotationId: id,
  kind: 'QUOTATION',
  templateVersion: 'v1',
  profileVersion: '1',
  fileName: 'quotation.docx',
  contentType: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
  sha256: 'a'.repeat(64),
  createdAt: '2026-10-02T00:00:00Z',
};
const workspace = {
  proposalId: id,
  quotationId: id,
  profileVersion: '2',
  firmName: 'Firm',
  history: 'Reviewed history',
  credentials: 'Reviewed credentials',
  methodology: 'Reviewed methodology',
  commonBlockers: [],
  letterBlockers: ['Record client acceptance.'],
  tenderBlockers: [],
  documents: [artifact],
  terms: {
    status: 'NOT_GENERATED', documentId: null, documentSha256: null, authorizationEvidenceId: null,
    authorizedAt: null, dispatchRecordId: null, recipientName: null, recipientEmail: null,
    recipientAuthorityBasis: null, dispatchedAt: null, dispatchChannel: null, dispatchEvidenceReference: null,
    acceptanceEvidenceId: null, acceptedAt: null,
    channel: null, evidenceReference: null, blocker: 'Generate the current engagement letter.',
    canRecordAuthorization: false, canRecordDispatch: false, canRecordAcceptance: false,
    signedPdfEvidence: null, canUploadSignedPdf: false, canVerifySignedPdf: false,
  },
};
describe('Commercial document contract', () => {
  it('keeps historical profile and immutable artifact identity', () => {
    const result = decodeDocuments(workspace);
    expect(result.profileVersion).toBe('2');
    expect(result.documents[0].profileVersion).toBe('1');
    expect(result.letterBlockers).toHaveLength(1);
  });
  it('rejects forged IDs, incomplete hashes and numeric revisions', () => {
    for (const change of [{ id: 'guessed' }, { sha256: 'a'.repeat(12) }, { profileVersion: 1 }])
      expect(() =>
        decodeDocuments({ ...workspace, documents: [{ ...artifact, ...change }] }),
      ).toThrow();
    expect(() => decodeDocuments({ ...workspace, profileVersion: 2 })).toThrow();
    expect(() => decodeDocuments({ ...workspace, quotationBlockers: [42] })).toThrow();
  });
  it('bounds artifact history and blocker messages', () => {
    expect(() => decodeDocuments({ ...workspace, documents: Array(101).fill(artifact) })).toThrow();
    expect(() =>
      decodeDocuments({ ...workspace, commonBlockers: Array(21).fill('Blocked') }),
    ).toThrow();
  });
  it('requires the staged, exact-letter terms workflow contract', () => {
    expect(decodeDocuments(workspace).terms.status).toBe('NOT_GENERATED');
    expect(() => decodeDocuments({ ...workspace, terms: { ...workspace.terms, status: 'SENT' } })).toThrow();
    expect(() => decodeDocuments({ ...workspace, terms: { ...workspace.terms, documentSha256: 'abc' } })).toThrow();
    expect(() => decodeDocuments({ ...workspace, terms: { ...workspace.terms, canRecordAcceptance: 'yes' } })).toThrow();
    const accepted = decodeDocuments({ ...workspace, terms: { ...workspace.terms, status: 'ACCEPTED', acceptanceEvidenceId: id,
      acceptedAt: '2026-10-02T00:00:00Z', channel: 'EMAIL', evidenceReference: 'mail-thread-17',
      dispatchChannel: 'SIGNED_LETTER', dispatchEvidenceReference: 'outbound-register-17' } });
    expect(accepted.terms.acceptanceEvidenceId).toBe(id);
    expect(accepted.terms.dispatchChannel).toBe('SIGNED_LETTER');
    expect(accepted.terms.dispatchEvidenceReference).toBe('outbound-register-17');
    expect(() => decodeDocuments({ ...workspace, terms: { ...workspace.terms, dispatchChannel: 'FAX' } })).toThrow();
  });
  it('decodes bounded exact signed-PDF evidence and rejects an incomplete digest or forged user', () => {
    const pending = {
      ...workspace.terms, status: 'SIGNED_PDF_PENDING', acceptanceEvidenceId: id,
      acceptedAt: '2026-10-02T00:00:00Z', channel: 'SIGNED_LETTER', evidenceReference: 'signed-letter-register-17',
      signedPdfEvidence: [{ id, fileName: 'signed-letter.pdf', sha256: 'c'.repeat(64),
        uploadedAt: '2026-10-02T00:00:00Z', uploadedByUserId: id, verifiedByUserId: null,
        verifiedAt: null, verificationReason: null }], canUploadSignedPdf: true, canVerifySignedPdf: true,
    };
    expect(decodeDocuments({ ...workspace, terms: pending }).terms.signedPdfEvidence?.[0].sha256).toBe('c'.repeat(64));
    expect(() => decodeDocuments({ ...workspace, terms: { ...pending,
      signedPdfEvidence: [{ ...pending.signedPdfEvidence[0], sha256: 'short' }] } })).toThrow();
    expect(() => decodeDocuments({ ...workspace, terms: { ...pending,
      signedPdfEvidence: [{ ...pending.signedPdfEvidence[0], uploadedByUserId: 'forged' }] } })).toThrow();
  });
});

describe('Commercial document command focus recovery', () => {
  let http: HttpTestingController;
  const workspaceUrl = '/api/ui/proposals/' + id + '/documents';
  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [CommercialDocuments],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(SessionService).current.set({ userId: id, firmId: id, generation: '1', staff: true });
  });
  afterEach(() => {
    http.verify({ ignoreCancelled: true });
    TestBed.resetTestingModule();
  });
  it('shows the server timeline blocker and refuses a new brief quotation command', () => {
    const fixture = TestBed.createComponent(CommercialDocuments);
    fixture.componentRef.setInput('proposalId', id);
    fixture.detectChanges(); TestBed.tick();
    http.expectOne(workspaceUrl).flush({ ...workspace, documents: [], quotationBlockers: ['Provide an estimated execution timeline.'] });
    fixture.detectChanges(); TestBed.tick();
    fixture.componentInstance.reviewed = true;
    fixture.detectChanges();
    const button = [...fixture.nativeElement.querySelectorAll('button')].find(
      (element) => element.textContent.trim() === 'Generate brief quotation',
    ) as HTMLButtonElement;
    expect(button.disabled).toBe(true);
    expect(fixture.nativeElement.textContent).toContain('Provide an estimated execution timeline.');
    fixture.componentInstance.generate('quotation');
    http.expectNone(workspaceUrl + '/quotation');
  });

  it('requires and records source evidence for manual engagement-letter dispatch', () => {
    const fixture = TestBed.createComponent(CommercialDocuments);
    fixture.componentRef.setInput('proposalId', id);
    fixture.detectChanges(); TestBed.tick();
    const terms = {
      ...workspace.terms, status: 'PARTNER_AUTHORIZED', documentId: id, documentSha256: 'b'.repeat(64),
      recipientName: 'Designated signatory', recipientEmail: 'signatory@example.test',
      recipientAuthorityBasis: 'DIRECTOR', canRecordAuthorization: false, canRecordDispatch: true,
    };
    http.expectOne(workspaceUrl).flush({ ...workspace, terms });
    fixture.detectChanges(); TestBed.tick();

    const button = [...fixture.nativeElement.querySelectorAll('button')].find(
      (element) => element.textContent.trim() === 'Record completed dispatch',
    ) as HTMLButtonElement;
    expect(button.disabled).toBe(true);
    const evidence = fixture.nativeElement.querySelector('input[maxlength="1000"]') as HTMLInputElement;
    evidence.value = 'outbound-register-17';
    evidence.dispatchEvent(new Event('input', { bubbles: true }));
    fixture.detectChanges();
    const assent = [...fixture.nativeElement.querySelectorAll('label.checkbox')].find(
      (label) => label.textContent.includes('completed dispatch'),
    )?.querySelector('input') as HTMLInputElement;
    assent.click();
    fixture.detectChanges(); TestBed.tick();
    expect(button.disabled).toBe(false);
    button.click();
    const request = http.expectOne('/api/ui/proposals/' + id + '/documents/' + id + '/dispatch');
    expect(request.request.body).toEqual({
      letterSha256: 'b'.repeat(64), channel: 'EMAIL', evidenceReference: 'outbound-register-17', reviewed: true,
    });
    request.flush({ id });
    fixture.detectChanges(); TestBed.tick();
    http.expectOne(workspaceUrl).flush({ ...workspace, terms: {
      ...terms, status: 'DISPATCHED', dispatchRecordId: id, dispatchedAt: '2026-10-02T00:00:00Z',
      dispatchChannel: 'EMAIL', dispatchEvidenceReference: 'outbound-register-17', canRecordDispatch: false,
      canRecordAcceptance: true,
    } });
  });

  it('uploads the exact signed PDF and separately records Partner verification against its digest', () => {
    const fixture = TestBed.createComponent(CommercialDocuments);
    fixture.componentRef.setInput('proposalId', id);
    fixture.detectChanges(); TestBed.tick();
    const pendingTerms = decodeDocuments({ ...workspace, documents: [], terms: {
      ...workspace.terms, status: 'SIGNED_PDF_PENDING', documentId: id, documentSha256: 'b'.repeat(64),
      acceptanceEvidenceId: id, acceptedAt: '2026-10-02T00:00:00Z', channel: 'SIGNED_LETTER',
      evidenceReference: 'signed-letter-register-17', canUploadSignedPdf: true, canVerifySignedPdf: false,
      signedPdfEvidence: [],
    } }).terms;
    http.expectOne(workspaceUrl).flush({ ...workspace, documents: [], terms: pendingTerms });
    fixture.detectChanges(); TestBed.tick();

    const file = new File(['%PDF-synthetic'], 'signed-terms.pdf', { type: 'application/pdf' });
    fixture.componentInstance.selectedSignedPdf = file;
    fixture.componentInstance.uploadSignedPdf(id, pendingTerms);
    const upload = http.expectOne(`/api/ui/proposals/${id}/documents/${id}/acceptance/${id}/signed-pdf`);
    expect(upload.request.method).toBe('POST');
    expect((upload.request.body as FormData).get('letterSha256')).toBe('b'.repeat(64));
    expect((upload.request.body as FormData).get('file')).toMatchObject({ name: 'signed-terms.pdf' });
    upload.flush({ id });
    fixture.detectChanges(); TestBed.tick();

    const candidate = { id, fileName: 'signed-terms.pdf', sha256: 'c'.repeat(64),
      uploadedAt: '2026-10-02T00:00:00Z', uploadedByUserId: id,
      verifiedByUserId: null, verifiedAt: null, verificationReason: null };
    const reviewTerms = decodeDocuments({ ...workspace, documents: [], terms: {
      ...pendingTerms, canUploadSignedPdf: true, canVerifySignedPdf: true, signedPdfEvidence: [candidate],
    } }).terms;
    http.expectOne(workspaceUrl).flush({ ...workspace, documents: [], terms: reviewTerms });
    fixture.detectChanges(); TestBed.tick();

    fixture.componentInstance.selectedSignedPdfEvidenceId = id;
    fixture.componentInstance.signedPdfVerificationReason = 'Compared signatory, complete terms and the exact retained bytes.';
    fixture.componentInstance.signedPdfVerificationReviewed = true;
    fixture.componentInstance.verifySignedPdf(id, reviewTerms);
    const verification = http.expectOne(`/api/ui/proposals/${id}/documents/${id}/acceptance/${id}/signed-pdfs/${id}/verification`);
    expect(verification.request.body).toEqual({
      letterSha256: 'b'.repeat(64), pdfSha256: 'c'.repeat(64),
      reason: 'Compared signatory, complete terms and the exact retained bytes.', reviewed: true,
    });
    verification.flush({ id });
    fixture.detectChanges(); TestBed.tick();
    http.expectOne(workspaceUrl).flush({ ...workspace, documents: [], terms: {
      ...reviewTerms, status: 'ACCEPTED', canVerifySignedPdf: false,
      signedPdfEvidence: [{ ...candidate, verifiedByUserId: id, verifiedAt: '2026-10-02T00:01:00Z',
        verificationReason: 'Compared signatory, complete terms and the exact retained bytes.' }],
    } });
    fixture.detectChanges(); TestBed.tick();
    expect(fixture.nativeElement.textContent).toContain('Partner verified the management-signed PDF');
    expect(fixture.nativeElement.querySelector('a[download="signed-terms.pdf"]')?.getAttribute('href'))
      .toContain(`/acceptance/${id}/signed-pdfs/${id}`);
    fixture.destroy();
  });

  it('focuses tender refusal status for retry and preserves later body interaction', () => {
    const fixture = TestBed.createComponent(CommercialDocuments);
    fixture.componentRef.setInput('proposalId', id);
    fixture.detectChanges();
    TestBed.tick();
    http.expectOne(workspaceUrl).flush(workspace);
    fixture.detectChanges();
    TestBed.tick();

    const startTender = () => {
      const textareas = fixture.nativeElement.querySelectorAll('textarea') as NodeListOf<HTMLTextAreaElement>;
      textareas[0].value = 'Reviewed synthetic team';
      textareas[0].dispatchEvent(new Event('input', { bubbles: true }));
      textareas[1].value = 'Reviewed synthetic timeline';
      textareas[1].dispatchEvent(new Event('input', { bubbles: true }));
      fixture.detectChanges();
      const assent = fixture.nativeElement.querySelector('input[type="checkbox"]') as HTMLInputElement;
      assent.click();
      fixture.detectChanges();
      TestBed.tick();
      const button = [...fixture.nativeElement.querySelectorAll('button')].find(
        (element) => element.textContent.trim() === 'Generate comprehensive proposal',
      ) as HTMLButtonElement;
      expect(fixture.componentInstance.data()).not.toBeNull();
      expect(button.disabled).toBe(false);
      button.focus();
      button.click();
      return { button, request: http.expectOne(workspaceUrl + '/tender') };
    };

    const first = startTender();
    expect(document.activeElement).toBe(first.button);
    first.request.flush(
      { code: 'revision.stale' },
      { status: 400, statusText: 'Bad Request' },
    );
    fixture.detectChanges();
    TestBed.tick();

    const status = fixture.nativeElement.querySelector('[role="status"]') as HTMLElement;
    expect(first.button.isConnected).toBe(false);
    expect(status.textContent).toContain(
      'Changed or unverifiable tender inputs require a newly approved quotation revision.',
    );
    expect(document.activeElement).toBe(status);

    const refresh = [...fixture.nativeElement.querySelectorAll('button')].find(
      (element) => element.textContent.trim() === 'Refresh document state',
    ) as HTMLButtonElement;
    refresh.focus();
    refresh.dispatchEvent(new Event('pointerdown', { bubbles: true }));
    refresh.click();
    http.expectOne(workspaceUrl).flush(workspace);
    fixture.detectChanges();
    TestBed.tick();

    const second = startTender();
    document.body.dispatchEvent(new Event('pointerdown', { bubbles: true }));
    second.request.flush(
      { code: 'revision.stale' },
      { status: 400, statusText: 'Bad Request' },
    );
    fixture.detectChanges();
    TestBed.tick();

    expect(second.button.isConnected).toBe(false);
    expect(document.activeElement).toBe(document.body);
    fixture.destroy();
  });
});
