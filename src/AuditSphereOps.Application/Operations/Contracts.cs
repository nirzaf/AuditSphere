using System.Text;
using AuditSphereOps.Domain.Acceptance;
using AuditSphereOps.Domain.Accounting;
using AuditSphereOps.Domain.Audit;
using AuditSphereOps.Domain.Completion;
using AuditSphereOps.Domain.Engagements;
using AuditSphereOps.Domain.Documents;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Records;
using AuditSphereOps.Domain.Reviews;
using AuditSphereOps.Domain.Security;
using AuditSphereOps.Domain.Microsoft365;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace AuditSphereOps.Application.Operations;

public interface IAuditSphereDbContext : IAsyncDisposable
{
  // Request-local observation only; never authorization and never persisted as business state.
  bool AdministratorOversightObserved { get; set; }
  DbSet<AdministratorOversightAccessEvent> AdministratorOversightAccessEvents { get; }
  DbSet<AssessmentCommandReceipt> AssessmentCommandReceipts { get; }
  DbSet<ResourcePlanningReceipt> ResourcePlanningReceipts { get; }
  DbSet<DurableOperation> DurableOperations { get; }
  DbSet<OperationAttempt> OperationAttempts { get; }
  DbSet<OperationEvent> OperationEvents { get; }
  DbSet<OperatorCommandEvent> OperatorCommandEvents { get; }
  DbSet<OperatorCommandReceipt> OperatorCommandReceipts { get; }
  DbSet<FirmSafetyState> FirmSafetyStates { get; }
  DbSet<RecoverySession> RecoverySessions { get; }
  DbSet<ClientSafetyState> ClientSafetyStates { get; }
  DbSet<TrialBalanceDataset> TrialBalanceDatasets { get; }
  DbSet<SourceAcceptanceDecision> SourceAcceptanceDecisions { get; }
  DbSet<TrialBalanceValidationIssue> TrialBalanceValidationIssues { get; }
  DbSet<StatementLayoutVersion> StatementLayoutVersions { get; }
  DbSet<StatementLayoutLine> StatementLayoutLines { get; }
  DbSet<StatementLayoutCommandReceipt> StatementLayoutCommandReceipts { get; }
  DbSet<TrialBalanceImportBatch> TrialBalanceImportBatches { get; }
  DbSet<TrialBalanceRow> TrialBalanceRows { get; }
  DbSet<MappingVersion> MappingVersions { get; }
  DbSet<MappingRule> MappingRules { get; }
  DbSet<MappingAllocation> MappingAllocations { get; }
  DbSet<AdjustedTrialBalanceSnapshot> AdjustedTrialBalanceSnapshots { get; }
  DbSet<AdjustedTrialBalanceRow> AdjustedTrialBalanceRows { get; }
  DbSet<AdjustmentJournal> AdjustmentJournals { get; }
  DbSet<AdjustmentLine> AdjustmentLines { get; }
  DbSet<JournalSourceReconciliation> JournalSourceReconciliations { get; }
  DbSet<AdjustmentPlan> AdjustmentPlans { get; }
  DbSet<AdjustmentPlanLine> AdjustmentPlanLines { get; }
  DbSet<FinancialPackage> FinancialPackages { get; }
  DbSet<FinancialPackageArtifact> FinancialPackageArtifacts { get; }
  DbSet<FinancialStatementPresentationRevision> FinancialStatementPresentationRevisions { get; }
  DbSet<FinancialStatementPresentationArtifact> FinancialStatementPresentationArtifacts { get; }
  DbSet<FinancialStatementComposition> FinancialStatementCompositions { get; }
  DbSet<FinancialPackageLine> FinancialPackageLines { get; }
  DbSet<FinancialPackageValidation> FinancialPackageValidations { get; }
  DbSet<FinancialPackageCashFlowLine> FinancialPackageCashFlowLines { get; }
  DbSet<FinancialPackageCashFlowAllocation> FinancialPackageCashFlowAllocations { get; }
  DbSet<FinancialPackageCashFlowScheduleAllocation> FinancialPackageCashFlowScheduleAllocations { get; }
  DbSet<FinancialPackageCashFlowMembershipSeal> FinancialPackageCashFlowMembershipSeals { get; }
  DbSet<FinancialPackageCashFlowSourceReview> FinancialPackageCashFlowSourceReviews { get; }
  DbSet<FinancialStatementContentReview> FinancialStatementContentReviews { get; }
  DbSet<FinancialPackageFxEffect> FinancialPackageFxEffects { get; }
  DbSet<FinancialPackageFxAssessment> FinancialPackageFxAssessments { get; }
  DbSet<FinancialPackageSeal> FinancialPackageSeals { get; }
  DbSet<FinancialPackageDisclosure> FinancialPackageDisclosures { get; }
  DbSet<Engagement> Engagements { get; }
  DbSet<EngagementCreation> EngagementCreations { get; }
  DbSet<BudgetPreparation> BudgetPreparations { get; }
  DbSet<BudgetApproval> BudgetApprovals { get; }
  DbSet<StaffingChange> StaffingChanges { get; }
  DbSet<EngagementHold> EngagementHolds { get; }
  DbSet<RepositoryBinding> RepositoryBindings { get; }
  DbSet<SyncCursor> SyncCursors { get; }
  DbSet<IntegrationCapability> IntegrationCapabilities { get; }
  DbSet<DocumentReference> DocumentReferences { get; }
  DbSet<DocumentSnapshot> DocumentSnapshots { get; }
  DbSet<PbcRequest> PbcRequests { get; }
  DbSet<PbcAcceptanceReceipt> PbcAcceptanceReceipts { get; }
  DbSet<PbcDocumentRegistration> PbcDocumentRegistrations { get; }
  DbSet<PbcStorageDisposition> PbcStorageDispositions { get; }
  DbSet<PbcStorageEvent> PbcStorageEvents { get; }
  DbSet<PbcStorageCommandReceipt> PbcStorageCommandReceipts { get; }
  DbSet<PbcUploadIntent> PbcUploadIntents { get; }
  DbSet<PbcUploadChunk> PbcUploadChunks { get; }
  DbSet<PbcCommunication> PbcCommunications { get; }
  DbSet<PbcReminderReceipt> PbcReminderReceipts { get; }
  DbSet<Workpaper> Workpapers { get; }
  DbSet<WorkpaperDraft> WorkpaperDrafts { get; }
  DbSet<WorkpaperSubmission> WorkpaperSubmissions { get; }
  DbSet<WorkpaperCommandEvent> WorkpaperCommandEvents { get; }
  DbSet<WorkpaperCommandReceipt> WorkpaperCommandReceipts { get; }
  DbSet<AuditPlanningCommandReceipt> AuditPlanningCommandReceipts { get; }
  DbSet<AuditCompletionVarianceCommandReceipt> AuditCompletionVarianceCommandReceipts { get; }
  DbSet<AuditCompletionGoingConcernCommandReceipt> AuditCompletionGoingConcernCommandReceipts { get; }
  DbSet<AuditBankReconciliationCommandReceipt> AuditBankReconciliationCommandReceipts { get; }
  DbSet<AuditCompletionSubsequentEventCommandReceipt> AuditCompletionSubsequentEventCommandReceipts { get; }
  DbSet<OpeningBalanceCommandReceipt> OpeningBalanceCommandReceipts { get; }
  DbSet<MaterialityAssessment> MaterialityAssessments { get; }
  DbSet<MaterialityApproval> MaterialityApprovals { get; }
  DbSet<PopulationVersion> PopulationVersions { get; }
  DbSet<AuditRisk> AuditRisks { get; }
  DbSet<AuditProcedure> AuditProcedures { get; }
  DbSet<AuditProcedureDefinitionRevision> AuditProcedureDefinitionRevisions { get; }
  DbSet<AuditProcedureApplicabilityDecision> AuditProcedureApplicabilityDecisions { get; }
  DbSet<AuditProgramVersion> AuditProgramVersions { get; }
  DbSet<AuditProgramProcedure> AuditProgramProcedures { get; }
  DbSet<EngagementAuditProgram> EngagementAuditPrograms { get; }
  DbSet<AuditProcedureResult> AuditProcedureResults { get; }
  DbSet<AuditProcedureReview> AuditProcedureReviews { get; }
  DbSet<AuditProcedureCommandReceipt> AuditProcedureCommandReceipts { get; }
  DbSet<AuditWorkprogramManagerApproval> AuditWorkprogramManagerApprovals { get; }
  DbSet<AuditSchedule> AuditSchedules { get; }
  DbSet<AuditScheduleSourceCapture> AuditScheduleSourceCaptures { get; }
  DbSet<AuditScheduleSourceReview> AuditScheduleSourceReviews { get; }
  DbSet<AuditBankReconciliation> AuditBankReconciliations { get; }
  DbSet<AuditBankReconciliationItem> AuditBankReconciliationItems { get; }
  DbSet<AuditScheduleRow> AuditScheduleRows { get; }
  DbSet<AuditSelection> AuditSelections { get; }
  DbSet<AuditSelectionItem> AuditSelectionItems { get; }
  DbSet<AuditItemTest> AuditItemTests { get; }
  DbSet<AuditItemTestReview> AuditItemTestReviews { get; }
  DbSet<AuditCutOffTestRecord> AuditCutOffTestRecords { get; }
  DbSet<AuditSubsequentMatchRecord> AuditSubsequentMatchRecords { get; }
  DbSet<OpeningBalanceVerification> OpeningBalanceVerifications { get; }
  DbSet<AnalyticalReviewVarianceInvestigation> AnalyticalReviewVarianceInvestigations { get; }
  DbSet<GoingConcernAssessment> GoingConcernAssessments { get; }
  DbSet<SubsequentEventReview> SubsequentEventReviews { get; }
  DbSet<AuditConfirmationCase> AuditConfirmationCases { get; }
  DbSet<AuditConfirmationBookedSource> AuditConfirmationBookedSources { get; }
  DbSet<AuditConfirmationClosure> AuditConfirmationClosures { get; }
  DbSet<AuditConfirmationResponse> AuditConfirmationResponses { get; }
  DbSet<AuditAlternativeProcedure> AuditAlternativeProcedures { get; }
  DbSet<AuditAreaAssessment> AuditAreaAssessments { get; }
  DbSet<AuditDifference> AuditDifferences { get; }
  DbSet<Finding> Findings { get; }
  DbSet<FindingAmendment> FindingAmendments { get; }
  DbSet<FindingCommandReceipt> FindingCommandReceipts { get; }
  DbSet<ReviewPoint> ReviewPoints { get; }
  DbSet<ReviewPointDispositionEvent> ReviewPointDispositionEvents { get; }
  DbSet<ReviewPointCommandReceipt> ReviewPointCommandReceipts { get; }
  DbSet<Approval> Approvals { get; }
  DbSet<ApprovalApplicability> ApprovalApplicabilities { get; }
  DbSet<ReleaseCandidate> ReleaseCandidates { get; }
  DbSet<Release> Releases { get; }
  DbSet<ReleaseCheckpoint> ReleaseCheckpoints { get; }
  DbSet<SignatureLineage> SignatureLineages { get; }
  DbSet<ProtectionAttestation> ProtectionAttestations { get; }
  DbSet<Archive> Archives { get; }
  DbSet<RecordsProfile> RecordsProfiles { get; }
  DbSet<ArchiveManifest> ArchiveManifests { get; }
  DbSet<ArchiveManifestEntry> ArchiveManifestEntries { get; }
  DbSet<ArchiveStructuredExport> ArchiveStructuredExports { get; }
  DbSet<RecordsActionEvidence> RecordsActionEvidences { get; }
  DbSet<RecordsAction> RecordsActions { get; }
  DbSet<LegalHold> LegalHolds { get; }
  DbSet<EqrCase> EqrCases { get; }
  DbSet<EqrDecision> EqrDecisions { get; }
  DbSet<WrittenRepresentation> WrittenRepresentations { get; }
  DbSet<EngagementAssignment> EngagementAssignments { get; }
  DbSet<global::AuditSphereOps.Domain.Audit.EngagementMilestonePlan> EngagementMilestonePlans { get; }
  DbSet<SpecialistClearance> SpecialistClearances { get; }
  DbSet<QuestionnaireTemplate> QuestionnaireTemplates { get; }
  DbSet<QuestionDefinition> QuestionDefinitions { get; }
  DbSet<SourceReceipt> SourceReceipts { get; }
  DbSet<EvidenceLink> EvidenceLinks { get; }
  DbSet<EvaluationResponse> EvaluationResponses { get; }
  DbSet<AcceptanceQuestionEvidenceAction> AcceptanceQuestionEvidenceActions { get; }
  DbSet<AcceptanceScoringRuleSetRevision> AcceptanceScoringRuleSetRevisions { get; }
  DbSet<AcceptanceScoringRuleSetDecision> AcceptanceScoringRuleSetDecisions { get; }
  DbSet<UnlistedServiceRouteRequest> UnlistedServiceRouteRequests { get; }
  DbSet<UnlistedServiceRouteDecision> UnlistedServiceRouteDecisions { get; }
  DbSet<AcceptanceDecision> AcceptanceDecisions { get; }
  DbSet<Lead> Leads { get; }
  DbSet<LeadActivityEvent> LeadActivityEvents { get; }
  DbSet<Opportunity> Opportunities { get; }
  DbSet<Proposal> Proposals { get; }
  DbSet<ProposalResponseRecord> ProposalResponseRecords { get; }
  DbSet<PracticeClient> PracticeClients { get; }
  DbSet<ClientLifecycleEvent> ClientLifecycleEvents { get; }
  DbSet<ClientContact> ClientContacts { get; }
  DbSet<ClientContactCreation> ClientContactCreations { get; }
  DbSet<ClientConversion> ClientConversions { get; }
  DbSet<ClientRelationship> ClientRelationships { get; }
  DbSet<ClientContactRouting> ClientContactRoutings { get; }
  DbSet<CorrespondenceDispatchRecord> CorrespondenceDispatchRecords { get; }
  DbSet<EngagementCommunicationNote> EngagementCommunicationNotes { get; }
  DbSet<WorkTask> WorkTasks { get; }
  DbSet<WorkflowTaskBinding> WorkflowTaskBindings { get; }
  DbSet<WorkflowTaskActivity> WorkflowTaskActivities { get; }
  DbSet<WorkflowTaskDependency> WorkflowTaskDependencies { get; }
  DbSet<WorkflowTaskEvidenceRule> WorkflowTaskEvidenceRules { get; }
  DbSet<WorkflowTaskApplicabilityProposal> WorkflowTaskApplicabilityProposals { get; }
  DbSet<WorkflowTaskApplicabilityDecision> WorkflowTaskApplicabilityDecisions { get; }
  DbSet<WorkflowTaskDependencyRevision> WorkflowTaskDependencyRevisions { get; }
  DbSet<WorkflowTemplate> WorkflowTemplates { get; }
  DbSet<WorkflowTemplateRevision> WorkflowTemplateRevisions { get; }
  DbSet<WorkflowTemplateStep> WorkflowTemplateSteps { get; }
  DbSet<WorkflowTemplateEvidenceRequirement> WorkflowTemplateEvidenceRequirements { get; }
  DbSet<WorkflowTemplateDependency> WorkflowTemplateDependencies { get; }
  DbSet<WorkflowTemplateDecision> WorkflowTemplateDecisions { get; }
  DbSet<WorkflowTaskPlanReceipt> WorkflowTaskPlanReceipts { get; }
  DbSet<WorkflowReminderRule> WorkflowReminderRules { get; }
  DbSet<WorkflowReminderRuleRevision> WorkflowReminderRuleRevisions { get; }
  DbSet<WorkflowReminderRuleDecision> WorkflowReminderRuleDecisions { get; }
  DbSet<TimeEntry> TimeEntries { get; }
  DbSet<TimeEntryChangeReceipt> TimeEntryChangeReceipts { get; }
  DbSet<TimeEntryReviewEvent> TimeEntryReviewEvents { get; }
  DbSet<RateCardVersion> RateCardVersions { get; }
  DbSet<EngagementBudget> EngagementBudgets { get; }
  DbSet<BudgetLine> BudgetLines { get; }
  DbSet<BillingAccount> BillingAccounts { get; }
  DbSet<BillingCommandReceipt> BillingCommandReceipts { get; }
  DbSet<FirmFinanceProfile> FirmFinanceProfiles { get; }
  DbSet<Invoice> Invoices { get; }
  DbSet<InvoicePaymentTermsRevision> InvoicePaymentTermsRevisions { get; }
  DbSet<InvoiceLine> InvoiceLines { get; }
  DbSet<Receipt> Receipts { get; }
  DbSet<ReceiptAllocation> ReceiptAllocations { get; }
  DbSet<ReceiptAllocationReversal> ReceiptAllocationReversals { get; }
  DbSet<CreditNote> CreditNotes { get; }
  DbSet<BillingSourceAllocation> BillingSourceAllocations { get; }
  DbSet<EngagementActivation> EngagementActivations { get; }
  DbSet<global::AuditSphereOps.Domain.Practice.TechnicalLibraryDocument> TechnicalLibraryDocuments { get; }
  DbSet<global::AuditSphereOps.Domain.Practice.TechnicalLibraryVersion> TechnicalLibraryVersions { get; }
  DbSet<global::AuditSphereOps.Domain.Practice.StaffCostRate> StaffCostRates { get; }
  DbSet<global::AuditSphereOps.Domain.Practice.FirmExpense> FirmExpenses { get; }
  DbSet<global::AuditSphereOps.Domain.Records.EngagementFileFreeze> EngagementFileFreezes { get; }
  DbSet<global::AuditSphereOps.Domain.Records.FileFreezeAmendment> FileFreezeAmendments { get; }
  DbSet<global::AuditSphereOps.Domain.Records.FileFreezeEarlyLock> FileFreezeEarlyLocks { get; }
  DbSet<global::AuditSphereOps.Domain.Records.FrozenAccessAttempt> FrozenAccessAttempts { get; }
  DbSet<global::AuditSphereOps.Domain.Records.DocumentLock> DocumentLocks { get; }
  DbSet<global::AuditSphereOps.Domain.Audit.ConfirmationCriticality> ConfirmationCriticalities { get; }
  DbSet<global::AuditSphereOps.Domain.Completion.ProcedureReviewNote> ProcedureReviewNotes { get; }
  DbSet<global::AuditSphereOps.Domain.Completion.ProcedureReviewNoteEvent> ProcedureReviewNoteEvents { get; }
  DbSet<global::AuditSphereOps.Domain.Completion.AuditDeliverable> AuditDeliverables { get; }
  DbSet<global::AuditSphereOps.Domain.Completion.SignedRepresentationLetter> SignedRepresentationLetters { get; }
  DbSet<global::AuditSphereOps.Domain.Completion.RepresentationLetterVerification> RepresentationLetterVerifications { get; }
  DbSet<global::AuditSphereOps.Domain.Completion.FirmSealSpecimen> FirmSealSpecimens { get; }
  DbSet<global::AuditSphereOps.Domain.Completion.CommercialDeliverableBundle> CommercialDeliverableBundles { get; }
  DbSet<global::AuditSphereOps.Domain.Completion.PartnerCompletionClearance> PartnerCompletionClearances { get; }
  DbSet<global::AuditSphereOps.Domain.Completion.AuditOpinionDecision> AuditOpinionDecisions { get; }
  DbSet<global::AuditSphereOps.Domain.Completion.SignatureSpecimen> SignatureSpecimens { get; }
  DbSet<global::AuditSphereOps.Domain.Completion.SignatureApplication> SignatureApplications { get; }
  DbSet<global::AuditSphereOps.Domain.Completion.ClientDeliverableReview> ClientDeliverableReviews { get; }
  DbSet<global::AuditSphereOps.Domain.Completion.ClientDeliverableComment> ClientDeliverableComments { get; }
  DbSet<global::AuditSphereOps.Domain.Completion.ClientBundleAcknowledgement> ClientBundleAcknowledgements { get; }
  DbSet<global::AuditSphereOps.Domain.Audit.AuditSamplingRun> AuditSamplingRuns { get; }
  DbSet<global::AuditSphereOps.Domain.Audit.ProcedureEvidenceLink> ProcedureEvidenceLinks { get; }
  DbSet<global::AuditSphereOps.Domain.Audit.PhysicalEvidenceItem> PhysicalEvidenceItems { get; }
  DbSet<global::AuditSphereOps.Domain.Audit.PhysicalEvidenceMovement> PhysicalEvidenceMovements { get; }
  DbSet<global::AuditSphereOps.Domain.Audit.ProcedurePhysicalLink> ProcedurePhysicalLinks { get; }
  DbSet<global::AuditSphereOps.Domain.Audit.AdHocProcedureInsertion> AdHocProcedureInsertions { get; }
  DbSet<global::AuditSphereOps.Domain.Audit.AdHocProcedureRevision> AdHocProcedureRevisions { get; }
  DbSet<global::AuditSphereOps.Domain.Practice.EngagementStaffAssignment> EngagementStaffAssignments { get; }
  DbSet<global::AuditSphereOps.Domain.Practice.StaffProfile> StaffProfiles { get; }
  DbSet<global::AuditSphereOps.Domain.Practice.StaffCertification> StaffCertifications { get; }
  DbSet<global::AuditSphereOps.Domain.Practice.StaffCertificationReview> StaffCertificationReviews { get; }
  DbSet<global::AuditSphereOps.Domain.Practice.StaffAvailability> StaffAvailabilities { get; }
  DbSet<global::AuditSphereOps.Domain.Practice.StaffAllocation> StaffAllocations { get; }
  DbSet<global::AuditSphereOps.Domain.Audit.MaterialityCalculation> MaterialityCalculations { get; }
  DbSet<global::AuditSphereOps.Domain.Audit.MaterialityRoundingDecision> MaterialityRoundingDecisions { get; }
  DbSet<global::AuditSphereOps.Domain.Audit.RiskBandAssessment> RiskBandAssessments { get; }
  DbSet<global::AuditSphereOps.Domain.Audit.RiskPartnerClearance> RiskPartnerClearances { get; }
  DbSet<global::AuditSphereOps.Domain.Audit.RiskOwnerAssignment> RiskOwnerAssignments { get; }
  DbSet<global::AuditSphereOps.Domain.Documents.ClientPortalFirstSignIn> ClientPortalFirstSignIns { get; }
  DbSet<global::AuditSphereOps.Domain.Documents.PbcRequestDelegation> PbcRequestDelegations { get; }
  DbSet<global::AuditSphereOps.Domain.Documents.ClientPortalIntent> ClientPortalIntents { get; }
  DbSet<QuotationVersion> QuotationVersions { get; }
  DbSet<CommercialApprovalRule> CommercialApprovalRules { get; }
  DbSet<QuotationApproval> QuotationApprovals { get; }
  DbSet<QuotationApprovalRevocation> QuotationApprovalRevocations { get; }
  DbSet<FirmPricingPolicy> FirmPricingPolicies { get; }
  DbSet<FirmCommercialProfile> FirmCommercialProfiles { get; }
  DbSet<CommercialDocument> CommercialDocuments { get; }
  DbSet<EngagementLetterAuthorizationEvidence> EngagementLetterAuthorizationEvidence { get; }
  DbSet<EngagementLetterAcceptanceEvidence> EngagementLetterAcceptanceEvidence { get; }
  DbSet<EngagementLetterSignedPdfEvidence> EngagementLetterSignedPdfEvidences { get; }
  DbSet<EngagementLetterSignedPdfVerification> EngagementLetterSignedPdfVerifications { get; }
  DbSet<EngagementFeeAgreement> EngagementFeeAgreements { get; }
  DbSet<FeeMilestone> FeeMilestones { get; }
  DbSet<CommercialNotification> CommercialNotifications { get; }
  DbSet<FirmAccount> FirmAccounts { get; }
  DbSet<FirmPeriod> FirmPeriods { get; }
  DbSet<FirmJournal> FirmJournals { get; }
  DbSet<FirmEndOfServiceTreatment> FirmEndOfServiceTreatments { get; }
  DbSet<FirmEndOfServiceAccrual> FirmEndOfServiceAccruals { get; }
  DbSet<FirmJournalLine> FirmJournalLines { get; }
  DbSet<FirmPosting> FirmPostings { get; }
  DbSet<FirmPostingLine> FirmPostingLines { get; }
  DbSet<LedgerSourceLink> LedgerSourceLinks { get; }
  DbSet<LedgerPostingReceipt> LedgerPostingReceipts { get; }
  DbSet<PeriodCloseDecision> PeriodCloseDecisions { get; }
  DbSet<AccountingCapabilityProfile> AccountingCapabilityProfiles { get; }
  DbSet<AccountingCapabilityAcceptance> AccountingCapabilityAcceptances { get; }
  DbSet<ClientReportingPeriod> ClientReportingPeriods { get; }
  DbSet<AppUser> Users { get; }
  DbSet<RoleGrant> RoleGrants { get; }
  DbSet<RoleGrantChangeEvidence> RoleGrantChangeEvidences { get; }
  DbSet<UserProfile> UserProfiles { get; }
  DbSet<Microsoft365SetupSession> Microsoft365SetupSessions { get; }
  DbSet<TenantConsentAttempt> TenantConsentAttempts { get; }
  DbSet<Microsoft365SetupDraft> Microsoft365SetupDrafts { get; }
  DbSet<Microsoft365ConnectionRevision> Microsoft365ConnectionRevisions { get; }
  DbSet<FirmWorkspaceConfiguration> FirmWorkspaceConfigurations { get; }
  DbSet<FolderTemplateVersion> FolderTemplateVersions { get; }
  DbSet<IntegrationVerificationEvidence> IntegrationVerificationEvidences { get; }
  DbSet<ClientWorkspace> ClientWorkspaces { get; }
  DbSet<ClientSharePointSite> ClientSharePointSites { get; }
  DbSet<ClientSiteWorkerHeartbeat> ClientSiteWorkerHeartbeats { get; }
  DbSet<DirectoryUserObservation> DirectoryUserObservations { get; }
  DbSet<UserAccessInvitation> UserAccessInvitations { get; }
  DbSet<TenantCapabilityVerification> TenantCapabilityVerifications { get; }
  DbSet<ManagedDirectoryGroup> ManagedDirectoryGroups { get; }
  DbSet<Microsoft365ExternalOperation> Microsoft365ExternalOperations { get; }
  DbSet<Microsoft365AdministrationEvent> Microsoft365AdministrationEvents { get; }
  DbSet<ClientOffboardingRecord> ClientOffboardingRecords { get; }
  DatabaseFacade Database { get; }
  Task<int> SaveChangesAsync(CancellationToken ct = default);
}

public interface IClientAccountingDbContext : IAuditSphereDbContext
{
  DbSet<ClientOperationalOpeningSuccessorProof> ClientOperationalOpeningSuccessorProofs { get; }
  DbSet<NativeTrialBalanceSource> NativeTrialBalanceSources { get; }
  DbSet<NativeGeneralLedgerSource> NativeGeneralLedgerSources { get; }
  DbSet<AdjustmentPlanAction> AdjustmentPlanActions { get; }
  DbSet<ClientBookkeepingCounterparty> ClientBookkeepingCounterparties { get; }
  DbSet<ClientSalesInvoiceDraft> ClientSalesInvoiceDrafts { get; }
  DbSet<ClientSalesInvoiceSubmission> ClientSalesInvoiceSubmissions { get; }
  DbSet<ClientSalesInvoiceDecision> ClientSalesInvoiceDecisions { get; }
  DbSet<ClientSalesInvoiceOpenItem> ClientSalesInvoiceOpenItems { get; }
  DbSet<ClientSalesCreditNoteSubmission> ClientSalesCreditNoteSubmissions { get; }
  DbSet<ClientSalesCreditNoteDecision> ClientSalesCreditNoteDecisions { get; }
  DbSet<ClientSalesCreditNoteLine> ClientSalesCreditNoteLines { get; }
  DbSet<ClientSalesCreditNoteOpenItem> ClientSalesCreditNoteOpenItems { get; }
  DbSet<ClientPurchaseInvoiceDraft> ClientPurchaseInvoiceDrafts { get; }
  DbSet<ClientPurchaseInvoiceSubmission> ClientPurchaseInvoiceSubmissions { get; }
  DbSet<ClientPurchaseInvoiceDecision> ClientPurchaseInvoiceDecisions { get; }
  DbSet<ClientPurchaseInvoiceOpenItem> ClientPurchaseInvoiceOpenItems { get; }
  DbSet<ClientPurchaseCreditNoteSubmission> ClientPurchaseCreditNoteSubmissions { get; }
  DbSet<ClientPurchaseCreditNoteDecision> ClientPurchaseCreditNoteDecisions { get; }
  DbSet<ClientPurchaseCreditNoteLine> ClientPurchaseCreditNoteLines { get; }
  DbSet<ClientPurchaseCreditNoteOpenItem> ClientPurchaseCreditNoteOpenItems { get; }
  DbSet<ClientOpenItemAllocationSubmission> ClientOpenItemAllocationSubmissions { get; }
  DbSet<ClientOpenItemAllocationLine> ClientOpenItemAllocationLines { get; }
  DbSet<ClientOpenItemAllocationDecision> ClientOpenItemAllocationDecisions { get; }
  DbSet<ClientManualSettlementOrigin> ClientManualSettlementOrigins { get; }
  DbSet<ClientCounterpartyAmendment> ClientCounterpartyAmendments { get; }
  DbSet<ClientCounterpartyAmendmentDecision> ClientCounterpartyAmendmentDecisions { get; }
  DbSet<ClientAccountingProfile> ClientAccountingProfiles { get; }
  DbSet<ClientAccountingProfileRevisionRecord> ClientAccountingProfileRevisionRecords { get; }
  DbSet<ClientGroup> ClientGroups { get; }
  DbSet<ClientGroupMembership> ClientGroupMemberships { get; }
  DbSet<GroupAccessGrant> GroupAccessGrants { get; }
  DbSet<ClientOperationalJournalReversal> ClientOperationalJournalReversals { get; }
  DbSet<ClientOperationalPostingReceipt> ClientOperationalPostingReceipts { get; }
  DbSet<ClientOperationalJournalSnapshot> ClientOperationalJournalSnapshots { get; }
  DbSet<ClientOperationalOpeningBalance> ClientOperationalOpeningBalances { get; }
  DbSet<ClientOperationalJournal> ClientOperationalJournals { get; }
  DbSet<ClientOperationalJournalLine> ClientOperationalJournalLines { get; }
  DbSet<ClientOperationalJournalDecision> ClientOperationalJournalDecisions { get; }
  DbSet<ClientPeriodAmendment> ClientPeriodAmendments { get; }
  DbSet<ClientReportingBook> ClientReportingBooks { get; }
  DbSet<OpeningBalanceBridge> OpeningBalanceBridges { get; }
  DbSet<OpeningBalanceBridgeReview> OpeningBalanceBridgeReviews { get; }
  DbSet<ClientPeriodRestatement> ClientPeriodRestatements { get; }
  DbSet<ClientChartVersion> ClientChartVersions { get; }
  DbSet<AccountingBackfillQuarantine> AccountingBackfillQuarantines { get; }
  DbSet<ClientAccount> ClientAccounts { get; }
  DbSet<ClientAccountRoleConfiguration> ClientAccountRoleConfigurations { get; }
  DbSet<ClientAccountRoleDecision> ClientAccountRoleDecisions { get; }
  DbSet<SourceAccountAlias> SourceAccountAliases { get; }
  DbSet<ReportingTaxonomyVersion> ReportingTaxonomyVersions { get; }
  DbSet<ReportingTaxonomyNode> ReportingTaxonomyNodes { get; }
  DbSet<ClientAccountingDimensionDefinition> ClientAccountingDimensionDefinitions { get; }
  DbSet<ClientAccountingDimensionSchemaRevisionRecord> ClientAccountingDimensionSchemaRevisions { get; }
  DbSet<ClientAccountingDimensionDefinitionRevisionRecord> ClientAccountingDimensionDefinitionRevisionRecords { get; }
  DbSet<ClientAccountingDimensionValueRevisionRecord> ClientAccountingDimensionValueRevisionRecords { get; }
  DbSet<SourceImportBatch> SourceImportBatches { get; }
  DbSet<GeneralLedgerImportChunk> GeneralLedgerImportChunks { get; }
  DbSet<GeneralLedgerTransaction> GeneralLedgerTransactions { get; }
  DbSet<GeneralLedgerLine> GeneralLedgerLines { get; }
  DbSet<GeneralLedgerCompletenessBridge> GeneralLedgerCompletenessBridges { get; }
  DbSet<AccountingReconciliation> AccountingReconciliations { get; }
  DbSet<AccountingReconciliationProof> AccountingReconciliationProofs { get; }
  DbSet<AccountingReconciliationItem> AccountingReconciliationItems { get; }
  DbSet<EclAssessment> EclAssessments { get; }
  DbSet<InventoryValuationAssessment> InventoryValuationAssessments { get; }
  DbSet<SpecialistAccountingSchedule> SpecialistAccountingSchedules { get; }
  DbSet<AnalyticalReview> AnalyticalReviews { get; }
  DbSet<JournalRiskFlag> JournalRiskFlags { get; }
  DbSet<AccountingEvidenceAuditLink> AccountingEvidenceAuditLinks { get; }
  DbSet<AccountingEvidenceAction> AccountingEvidenceActions { get; }
  DbSet<AccountingAnalysisPreparation> AccountingAnalysisPreparations { get; }
  DbSet<PeriodMaintenanceReceipt> PeriodMaintenanceReceipts { get; }
  DbSet<AccountingReconciliationPreparation> AccountingReconciliationPreparations { get; }
  DbSet<SpecialistSchedulePreparation> SpecialistSchedulePreparations { get; }
  DbSet<ValuationPreparation> ValuationPreparations { get; }
  DbSet<ConsolidationScopeVersion> ConsolidationScopeVersions { get; }
  DbSet<ConsolidationComponent> ConsolidationComponents { get; }
  DbSet<ExternalComponentPack> ExternalComponentPacks { get; }
  DbSet<ExternalComponentPackLine> ExternalComponentPackLines { get; }
  DbSet<OwnershipInterestVersion> OwnershipInterestVersions { get; }
  DbSet<IntercompanyMatch> IntercompanyMatches { get; }
  DbSet<ConsolidationJournal> ConsolidationJournals { get; }
  DbSet<ConsolidationJournalLine> ConsolidationJournalLines { get; }
  DbSet<ConsolidationMatchReservation> ConsolidationMatchReservations { get; }
  DbSet<AdvancedConsolidationMethodSchedule> AdvancedConsolidationMethodSchedules { get; }
  DbSet<AdvancedConsolidationExecution> AdvancedConsolidationExecutions { get; }
  DbSet<ConsolidationRun> ConsolidationRuns { get; }
  DbSet<ConsolidationRunLine> ConsolidationRunLines { get; }
  DbSet<GroupDeliverable> GroupDeliverables { get; }
  DbSet<ExchangeRateSetVersion> ExchangeRateSetVersions { get; }
  DbSet<ExchangeRate> ExchangeRates { get; }
  DbSet<TranslationPolicyVersion> TranslationPolicyVersions { get; }
  DbSet<TranslationResult> TranslationResults { get; }
  DbSet<CurrencyRemeasurementSchedule> CurrencyRemeasurementSchedules { get; }
  DbSet<CurrencyRemeasurementItem> CurrencyRemeasurementItems { get; }
  DbSet<FinancialPackageEquityLine> FinancialPackageEquityLines { get; }
  DbSet<FinancialPackageEquityTransfer> FinancialPackageEquityTransfers { get; }
  DbSet<FinancialPackageNoteLine> FinancialPackageNoteLines { get; }
  DbSet<FinancialPackageReviewDecision> FinancialPackageReviewDecisions { get; }
}

public interface IAdjustmentJournalDbContext : IAuditSphereDbContext
{
  DbSet<AdjustmentJournalManagementDecision> AdjustmentJournalManagementDecisions { get; }
  DbSet<AdjustmentJournalAction> AdjustmentJournalActions { get; }
}

/// <summary>Exact persistence capability used by the append-only secondary archive-copy workflow.</summary>
public interface IRecordsArchiveCopyDbContext : IAuditSphereDbContext
{
  DbSet<ArchiveCopyTargetRevision> ArchiveCopyTargetRevisions { get; }
  DbSet<ArchiveCopyFileReceipt> ArchiveCopyFileReceipts { get; }
  DbSet<ArchiveCopyPermissionObservation> ArchiveCopyPermissionObservations { get; }
}

/// <summary>Client CRM update capability with its append-only maintenance receipt set.</summary>
public interface IClientMaintenanceDbContext : IAuditSphereDbContext
{
  DbSet<ClientMaintenanceReceipt> ClientMaintenanceReceipts { get; }
}

public interface IAuditSphereDbContextFactory
{
  Task<IAuditSphereDbContext> CreateAsync(CancellationToken ct = default);
}

public sealed record OperationRequest(Guid FirmId, Guid? ClientId, Guid? EngagementId,
  string Kind, Guid TargetId, long ExpectedRevision, string IdempotencyKey,
  string PayloadJson, Guid? OriginatorId = null);

public sealed record OperationResult(string Identity, string Digest);
public sealed record OperationDefinition(string Kind, OperationMode Mode, OperationAuthority Authority,
  int SchemaVersion = 1, string Group = "general");

public sealed record WorkerOptions(Guid FirmId, string EnvironmentName = "Development",
  bool AllowSimulationAdapters = false, bool ExternalEffectsEnabled = false,
  string Group = "general", long DeploymentEpoch = 1, int LeaseSeconds = 60,
  int RenewalSeconds = 20, int MaxAttempts = 5)
{
  public void Validate(IEnumerable<OperationDefinition> definitions)
  {
    if (FirmId == Guid.Empty || DeploymentEpoch < 1 || string.IsNullOrWhiteSpace(Group) ||
        LeaseSeconds < 3 || RenewalSeconds < 1 || RenewalSeconds >= LeaseSeconds || MaxAttempts is < 1 or > 20)
      throw new InvalidOperationException("Invalid worker scope or lease configuration.");
    var declared = definitions.ToArray();
    if (ExternalEffectsEnabled)
    {
      // The host admits Production live groups only through WorkerCapabilityProfile approval.
      if (EnvironmentName is not ("Acceptance" or "Production") || AllowSimulationAdapters || declared.Any(d =>
          !Enum.IsDefined(d.Mode) || !Enum.IsDefined(d.Authority) ||
          string.IsNullOrWhiteSpace(d.Kind) || string.IsNullOrWhiteSpace(d.Group) || d.SchemaVersion < 1 ||
          d.Mode != OperationMode.LIVE || d.Authority != OperationAuthority.LIVE_PROVIDER))
        throw new InvalidOperationException("Live providers require isolated Acceptance or approved Production composition.");
      return;
    }
    if (EnvironmentName is not ("Development" or "Test" or "Acceptance" or "Production"))
      throw new InvalidOperationException("External effects are disabled outside local validation, Acceptance or Production environments.");
    if (declared.Any(d => !Enum.IsDefined(d.Mode) || !Enum.IsDefined(d.Authority) ||
        string.IsNullOrWhiteSpace(d.Kind) || string.IsNullOrWhiteSpace(d.Group) || d.SchemaVersion < 1 ||
        (d.Mode == OperationMode.LOCAL && d.Authority != OperationAuthority.LOCAL_VALIDATION) ||
        (d.Mode == OperationMode.SIMULATED && d.Authority != OperationAuthority.SIMULATION) || d.Mode == OperationMode.LIVE ||
        (d.Mode == OperationMode.SIMULATED && (EnvironmentName != "Test" || !AllowSimulationAdapters))))
      throw new InvalidOperationException("Simulation handlers require explicit Test composition.");
  }
}

public interface IOperationHandler
{
  OperationDefinition Definition { get; }
  // Opt in when publication needs the firm fence exclusively; the store takes it before client and target locks.
  bool RequiresExclusiveFirmLock => false;
  string NormalizePayload(OperationRequest request);
  // Called under firm/client guards, before locking the operation row.
  Task LockTargetAsync(IAuditSphereDbContext db, DurableOperation operation, CancellationToken ct);
  // All local publication uses the supplied transaction. Never call a provider here.
  Task<OperationResult> PublishAsync(IAuditSphereDbContext db, DurableOperation operation,
    OperationResult? verifiedRemoteResult, CancellationToken ct);
  Task<OperationResult> ExecuteEffectAsync(DurableOperation operation, CancellationToken ct);
  Task<OperationResult> ReconcileAsync(DurableOperation operation, CancellationToken ct);
}

public sealed class OperationBlockedException(string code, bool authorization = false) : Exception(code)
{
  public string Code { get; } = code;
  public bool Authorization { get; } = authorization;
}

// Only handlers that can prove no effect occurred may raise this exception.
public sealed class SafeRetryException(TimeSpan? retryAfter = null) : Exception("safe-retry")
{
  public TimeSpan? RetryAfter { get; } = retryAfter;
}

// A policy deferral proves that no provider effect occurred and does not consume an execution attempt.
public sealed class OperationDeferredException(TimeSpan retryAfter) : Exception("policy-deferred")
{
  public const string ErrorCode = "policy-deferred";
  public TimeSpan RetryAfter { get; } = retryAfter;
}

public sealed class OperationOwnershipLostException() : Exception("operation-ownership-lost");

public interface IOperationStore
{
  Task<CommandResult<Guid>> EnqueueAsync(IAuditSphereDbContext db, OperationRequest request,
    IOperationHandler handler, CancellationToken ct);
  Task<DurableOperation?> ClaimAsync(WorkerOptions options, IReadOnlyList<OperationDefinition> definitions,
    string owner, bool reconciliation, CancellationToken ct);
  Task<bool> ValidateAsync(DurableOperation op, WorkerOptions options, IOperationHandler handler, CancellationToken ct);
  Task<bool> RenewAsync(DurableOperation op, WorkerOptions options, CancellationToken ct);
  Task<bool> TransitionAsync(DurableOperation op, WorkerOptions options, OperationState next,
    string? error, TimeSpan? delay, CancellationToken ct);
  Task<bool> CompleteAsync(DurableOperation op, WorkerOptions options, IOperationHandler handler,
    OperationResult? remote, CancellationToken ct);
  Task<int> ReapAsync(WorkerOptions options, CancellationToken ct);
}

public sealed class DurableOperationRegistry
{
  private readonly IReadOnlyDictionary<string, IOperationHandler> handlers;
  public DurableOperationRegistry(IEnumerable<IOperationHandler> handlers, WorkerOptions options)
  {
    this.handlers = handlers.ToDictionary(h => h.Definition.Kind, StringComparer.Ordinal);
    options.Validate(Definitions);
  }
  public IReadOnlyList<OperationDefinition> Definitions => handlers.Values.Select(h => h.Definition).ToArray();
  public IOperationHandler Resolve(string kind) => handlers.TryGetValue(kind, out var handler)
    ? handler : throw new OperationBlockedException("unsupported-operation");
}

public static class OperationEncoding
{
  // Versioned length-prefixed UTF-8 fields; not a document/approval manifest format.
  public static byte[] Encode(OperationRequest r, OperationDefinition d, string payload)
  {
    using var stream = new MemoryStream();
    using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
    foreach (var field in new[] { "operation-request.v1", r.FirmId.ToString("D"),
      r.ClientId?.ToString("D") ?? "", r.EngagementId?.ToString("D") ?? "", d.Kind,
      d.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), d.Group,
      d.Mode.ToString(), d.Authority.ToString(), r.TargetId.ToString("D"),
      r.ExpectedRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
      r.OriginatorId?.ToString("D") ?? "", payload }) writer.Write(field);
    return stream.ToArray();
  }

  public static bool Matches(DurableOperation op, IOperationHandler handler)
  {
    var d = handler.Definition;
    var request = new OperationRequest(op.FirmId, op.ClientId, op.EngagementId, op.OperationKind,
      op.TargetId, op.ExpectedRevision, op.IdempotencyKey, op.PayloadJson, op.OriginatorId);
    var payload = handler.NormalizePayload(request);
    var bytes = Encode(request, d, payload);
    return op.SchemaVersion == d.SchemaVersion && op.ExecutionGroup == d.Group &&
      op.ExecutionMode == d.Mode && op.AuthorityMode == d.Authority &&
      op.RequestBytes.AsSpan().SequenceEqual(bytes) && Hashing.Sha256Hex(bytes) == op.RequestDigest;
  }
}
