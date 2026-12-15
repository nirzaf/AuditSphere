#!/usr/bin/env python3
"""Complete API coverage through verified, sequential, fresh-testhost shards.

Containment by process exit, not a production rate-limiter fix. No test is omitted.
Uses only the SDK and xUnit assemblies already pinned/restored by the release job.
"""
from __future__ import annotations

import argparse
from collections import Counter, defaultdict
import hashlib
import json
import math
import os
from pathlib import Path
import shutil
import signal
import subprocess
import sys
import time
import xml.etree.ElementTree as ET

MAX_ROWS = 24
RUNNER_GROUPS = 2
# Exact-source release-verification run 48962468864 crossed the 3 GiB process-group
# RSS ceiling even with xUnit collection parallelism disabled: sequential collections
# retained host/model graphs in one testhost. Give each complete fixture collection a
# fresh process. Never split a collection or its fixtures.
MAX_COLLECTIONS = 1
# Release verification runs 46062526987 and 47650904288 hit the RSS limit in
# co-located statement/completeness/accounting and workpaper/budget/variance
# collections. Keep those complete collections separate, including the
# dedicated two-model migration fixture; never split a fixture collection.
# Runs 48633319231 and 48662920667 hit the same ceiling in additional
# co-located shards. Isolate each measured cohort's complete collections.
ISOLATED_API_CLASSES = frozenset({
    "AuditSphereOps.Api.Tests.AccountingAnalysisReviewApiTests",
    "AuditSphereOps.Api.Tests.AccountingPreparationCreationApiTests",
    "AuditSphereOps.Api.Tests.AdjustmentPlanReviewApiTests",
    "AuditSphereOps.Api.Tests.AdministrationAccessInvitationApiTests",
    "AuditSphereOps.Api.Tests.AngularRoutingContractTests",
    "AuditSphereOps.Api.Tests.BudgetApprovalReviewApiTests",
    "AuditSphereOps.Api.Tests.CompletionVarianceCommandsApiTests",
    "AuditSphereOps.Api.Tests.DirectoryContinuationTests",
    "AuditSphereOps.Api.Tests.GeneralLedgerCompletenessApiTests",
    "AuditSphereOps.Api.Tests.GeneralLedgerCompletenessMigrationApiTests",
    "AuditSphereOps.Api.Tests.GraphDirectoryReaderTests",
    "AuditSphereOps.Api.Tests.PbcHttpTests",
    "AuditSphereOps.Api.Tests.RequestCorrelationTests",
    "AuditSphereOps.Api.Tests.StandaloneApiHostTests",
    "AuditSphereOps.Api.Tests.StatementReviewApiTests",
    "AuditSphereOps.Api.Tests.TenantConsentRedirectTests",
    "AuditSphereOps.Api.Tests.TenantOperationsApiTests",
    "AuditSphereOps.Api.Tests.UiContractTests",
    "AuditSphereOps.Api.Tests.WorkpaperCommandReceiptApiTests",
})
# These individually resource-heavy cases each own fresh PostgreSQL databases and
# dispose any API hosts they create. They use no shared static state or class/collection
# fixtures. Changes require inventory review.
ISOLATED_API_CASES = frozenset({
    # The migration-template regression test remains an ordinary exact-suite
    # assignment. Runner setup prepares each isolated PostgreSQL service through
    # its shared helper without invoking this test case a second time.
    ("AuditSphereOps.Api.Tests.ApiTestDatabaseTemplateWarmupTests", "CompleteMigrationTemplateClonesAllAppliedMigrations",
     "AuditSphereOps.Api.Tests.ApiTestDatabaseTemplateWarmupTests.CompleteMigrationTemplateClonesAllAppliedMigrations"),
    ("AuditSphereOps.Api.Tests.OperationRecoverySafetyApiTests", "ClientScopedAdministratorAndForeignOrGuessedOperationRemainDenied",
     "AuditSphereOps.Api.Tests.OperationRecoverySafetyApiTests.ClientScopedAdministratorAndForeignOrGuessedOperationRemainDenied"),
    ("AuditSphereOps.Api.Tests.OperationRecoverySafetyApiTests", "HttpLiftCannotBypassApprovalAndApprovedRestartAtomicallyLeavesQuarantine",
     "AuditSphereOps.Api.Tests.OperationRecoverySafetyApiTests.HttpLiftCannotBypassApprovalAndApprovedRestartAtomicallyLeavesQuarantine"),
    ("AuditSphereOps.Api.Tests.OperationRecoverySafetyApiTests", "OperatorCommandEvidenceTablesRejectTruncate",
     "AuditSphereOps.Api.Tests.OperationRecoverySafetyApiTests.OperatorCommandEvidenceTablesRejectTruncate"),
    ("AuditSphereOps.Api.Tests.OperationRecoverySafetyApiTests", "LegacyHttpRecoveryAliasesCannotBypassPreviewAssentAndReceipt",
     "AuditSphereOps.Api.Tests.OperationRecoverySafetyApiTests.LegacyHttpRecoveryAliasesCannotBypassPreviewAssentAndReceipt"),
    ("AuditSphereOps.Api.Tests.OperationRecoverySafetyApiTests", "RevocationWinningFirmLockRefusesHttpMutation",
     'AuditSphereOps.Api.Tests.OperationRecoverySafetyApiTests.RevocationWinningFirmLockRefusesHttpMutation(action: "lift-quarantine")'),
    ("AuditSphereOps.Api.Tests.OperationRecoverySafetyApiTests", "RevocationWinningFirmLockRefusesHttpMutation",
     'AuditSphereOps.Api.Tests.OperationRecoverySafetyApiTests.RevocationWinningFirmLockRefusesHttpMutation(action: "cancel")'),
    ("AuditSphereOps.Api.Tests.OperationRecoverySafetyApiTests", "RevocationWinningFirmLockRefusesHttpMutation",
     'AuditSphereOps.Api.Tests.OperationRecoverySafetyApiTests.RevocationWinningFirmLockRefusesHttpMutation(action: "retry")'),
    ("AuditSphereOps.Api.Tests.PortfolioSiblingIsolationApiTests", "SameFirmSiblingCannotChangeScopedPortfolioCountsOrExport",
     "AuditSphereOps.Api.Tests.PortfolioSiblingIsolationApiTests.SameFirmSiblingCannotChangeScopedPortfolioCountsOrExport(engagementScoped: False)"),
    ("AuditSphereOps.Api.Tests.PortfolioSiblingIsolationApiTests", "SameFirmSiblingCannotChangeScopedPortfolioCountsOrExport",
     "AuditSphereOps.Api.Tests.PortfolioSiblingIsolationApiTests.SameFirmSiblingCannotChangeScopedPortfolioCountsOrExport(engagementScoped: True)"),
    # Exact-source run 49091213209 measured 3,226,091,520 bytes for the four-case
    # RemeasurementApiTests collection and 3,230,740,480 bytes for the six-case
    # MappingApprovalApiTests collection. Every case owns its database and API
    # factory and has no class fixture; isolate each exact case to release the
    # retained EF/API host graph between processes without splitting fixtures.
    ("AuditSphereOps.Api.Tests.RemeasurementApiTests", "ExactScope_ExpiredWiderGrant_GuessedIds_AndEpochRevocation_DoNotDiscloseInputs",
     "AuditSphereOps.Api.Tests.RemeasurementApiTests.ExactScope_ExpiredWiderGrant_GuessedIds_AndEpochRevocation_DoNotDiscloseInputs"),
    ("AuditSphereOps.Api.Tests.RemeasurementApiTests", "ReviewedPreparation_IsExact_Idempotent_AndRequiresIndependentCurrentApproval",
     "AuditSphereOps.Api.Tests.RemeasurementApiTests.ReviewedPreparation_IsExact_Idempotent_AndRequiresIndependentCurrentApproval"),
    ("AuditSphereOps.Api.Tests.RemeasurementApiTests", "HistoricalMissingGlLineage_IsReadable_WithoutInventingApprovalEligibility",
     "AuditSphereOps.Api.Tests.RemeasurementApiTests.HistoricalMissingGlLineage_IsReadable_WithoutInventingApprovalEligibility"),
    ("AuditSphereOps.Api.Tests.RemeasurementApiTests", "SourceChanges_InvalidateReviewedPreparation_AndPersistStaleApprovalOutcome",
     "AuditSphereOps.Api.Tests.RemeasurementApiTests.SourceChanges_InvalidateReviewedPreparation_AndPersistStaleApprovalOutcome"),
    ("AuditSphereOps.Api.Tests.MappingApprovalApiTests", "ChangedSourceGenerationTaxonomyChartAndClosedBookRefuseTheReviewedSnapshot",
     "AuditSphereOps.Api.Tests.MappingApprovalApiTests.ChangedSourceGenerationTaxonomyChartAndClosedBookRefuseTheReviewedSnapshot"),
    ("AuditSphereOps.Api.Tests.MappingApprovalApiTests", "SelfReviewHiddenScopeNullAssentAndRevocationFailClosed",
     "AuditSphereOps.Api.Tests.MappingApprovalApiTests.SelfReviewHiddenScopeNullAssentAndRevocationFailClosed"),
    ("AuditSphereOps.Api.Tests.MappingApprovalApiTests", "LateEpochChangeRollsBackApprovalAndInputGeneration",
     "AuditSphereOps.Api.Tests.MappingApprovalApiTests.LateEpochChangeRollsBackApprovalAndInputGeneration"),
    ("AuditSphereOps.Api.Tests.MappingApprovalApiTests", "UnsealedSourceCannotBecomeAnApprovedMapping",
     "AuditSphereOps.Api.Tests.MappingApprovalApiTests.UnsealedSourceCannotBecomeAnApprovedMapping"),
    ("AuditSphereOps.Api.Tests.MappingApprovalApiTests", "ImmutableAllocationUpdatesAreRefusedAndNewInvalidSplitsStaleTheReview",
     "AuditSphereOps.Api.Tests.MappingApprovalApiTests.ImmutableAllocationUpdatesAreRefusedAndNewInvalidSplitsStaleTheReview"),
    ("AuditSphereOps.Api.Tests.MappingApprovalApiTests", "FreshIndependentReviewSerializesConcurrentApprovalAndPreservesAllocations",
     "AuditSphereOps.Api.Tests.MappingApprovalApiTests.FreshIndependentReviewSerializesConcurrentApprovalAndPreservesAllocations"),
    # Exact-source run 49232692311 crossed the unchanged 3 GiB process-group RSS
    # ceiling in the two-test analytical-preparation collection (3,229,675,520
    # bytes) and the three-test workflow-evidence collection (3,247,628,288
    # bytes). Both groups used fresh databases and disposed their hosts, but the
    # testhost retained EF/API graphs between cases. These cases have no shared
    # xUnit fixtures; run each in a fresh process to release those graphs.
    ("AuditSphereOps.Api.Tests.AnalyticalPreparationApiTests", "PeriodScopeAndClosedOrRevokedSessionsFailClosed",
     "AuditSphereOps.Api.Tests.AnalyticalPreparationApiTests.PeriodScopeAndClosedOrRevokedSessionsFailClosed"),
    ("AuditSphereOps.Api.Tests.AnalyticalPreparationApiTests", "ReviewedAnalyticalPreparationIsScopedIdempotentAndKeepsIndependentReviewWritable",
     "AuditSphereOps.Api.Tests.AnalyticalPreparationApiTests.ReviewedAnalyticalPreparationIsScopedIdempotentAndKeepsIndependentReviewWritable"),
    ("AuditSphereOps.Api.Tests.WorkflowEvidenceApiTests", "DisabledExperienceDoesNotExposePrerequisiteOrReceiptRoutes",
     "AuditSphereOps.Api.Tests.WorkflowEvidenceApiTests.DisabledExperienceDoesNotExposePrerequisiteOrReceiptRoutes"),
    ("AuditSphereOps.Api.Tests.WorkflowEvidenceApiTests", "ApplicabilityBoundaryPreservesExactInt64CookieCsrfScopeAndMandatoryTaskProtection",
     "AuditSphereOps.Api.Tests.WorkflowEvidenceApiTests.ApplicabilityBoundaryPreservesExactInt64CookieCsrfScopeAndMandatoryTaskProtection"),
    ("AuditSphereOps.Api.Tests.WorkflowEvidenceApiTests", "EvidenceChangesRequireCookieCsrfManagerScopeAndCurrentRevisionAndRecoverOnlyTheOwnersReceipt",
     "AuditSphereOps.Api.Tests.WorkflowEvidenceApiTests.EvidenceChangesRequireCookieCsrfManagerScopeAndCurrentRevisionAndRecoverOnlyTheOwnersReceipt"),
    # Exact-source run 49245209738 measured the three-case ValuationPreparationApiTests
    # collection at 3,228,151,808 bytes, above the unchanged 3 GiB cap. All cases are
    # fixture-free; isolate them in fresh processes after bounding the dual-host case.
    ("AuditSphereOps.Api.Tests.ValuationPreparationApiTests", "MissingUnsupportedStaleClosedAndRevokedInputsNeverCreateValuations",
     "AuditSphereOps.Api.Tests.ValuationPreparationApiTests.MissingUnsupportedStaleClosedAndRevokedInputsNeverCreateValuations"),
    ("AuditSphereOps.Api.Tests.ValuationPreparationApiTests", "SourceOnlyReconciliationBlocksValuationPreparationForBothMethods",
     "AuditSphereOps.Api.Tests.ValuationPreparationApiTests.SourceOnlyReconciliationBlocksValuationPreparationForBothMethods"),
    ("AuditSphereOps.Api.Tests.ValuationPreparationApiTests", "CurrentPreparationSchemaCannotBeDowngradedAndSourceRemainsUnchanged",
     "AuditSphereOps.Api.Tests.ValuationPreparationApiTests.CurrentPreparationSchemaCannotBeDowngradedAndSourceRemainsUnchanged"),
    # Exact-source run 48987394637 hit the 3 GiB RSS limit in one 19-case portal
    # collection and one four-case workspace-provisioning collection. Each test case
    # has no xUnit class/collection fixture and creates its own PostgreSQL database;
    # isolate complete cases to release their EF/API host graphs between processes.
    ("AuditSphereOps.Api.Tests.UiPortalContractTests", "PortalUploadResume_RotatesCapabilityForExactFileAndKeepsItOutOfReads",
     "AuditSphereOps.Api.Tests.UiPortalContractTests.PortalUploadResume_RotatesCapabilityForExactFileAndKeepsItOutOfReads"),
    ("AuditSphereOps.Api.Tests.UiPortalContractTests", "PortalRequestReads_RecheckRequestAndGrantAfterCommunicationsAreRead",
     'AuditSphereOps.Api.Tests.UiPortalContractTests.PortalRequestReads_RecheckRequestAndGrantAfterCommunicationsAreRead(route: "history", mutation: "grant", expectedStatus: Forbidden, expectedCode: "scope.denied")'),
    ("AuditSphereOps.Api.Tests.UiPortalContractTests", "PortalRequestReads_RecheckRequestAndGrantAfterCommunicationsAreRead",
     'AuditSphereOps.Api.Tests.UiPortalContractTests.PortalRequestReads_RecheckRequestAndGrantAfterCommunicationsAreRead(route: "detail", mutation: "primary", expectedStatus: Conflict, expectedCode: "generation.stale")'),
    ("AuditSphereOps.Api.Tests.UiPortalContractTests", "PortalRequestReads_RecheckRequestAndGrantAfterCommunicationsAreRead",
     'AuditSphereOps.Api.Tests.UiPortalContractTests.PortalRequestReads_RecheckRequestAndGrantAfterCommunicationsAreRead(route: "detail", mutation: "owner", expectedStatus: Forbidden, expectedCode: "scope.denied")'),
    ("AuditSphereOps.Api.Tests.UiPortalContractTests", "PortalHomeActionsRecheckRequestStateRevisionAndTheReplyOnlyWindow",
     'AuditSphereOps.Api.Tests.UiPortalContractTests.PortalHomeActionsRecheckRequestStateRevisionAndTheReplyOnlyWindow(mutation: "revision", initialState: "SENT", triggerTable: "financial_packages", expectedStatus: Conflict)'),
    ("AuditSphereOps.Api.Tests.UiPortalContractTests", "PortalRequestReads_RecheckRequestAndGrantAfterCommunicationsAreRead",
     'AuditSphereOps.Api.Tests.UiPortalContractTests.PortalRequestReads_RecheckRequestAndGrantAfterCommunicationsAreRead(route: "history", mutation: "revision", expectedStatus: Conflict, expectedCode: "generation.stale")'),
    ("AuditSphereOps.Api.Tests.UiPortalContractTests", "PortalRequestReads_RecheckRequestAndGrantAfterCommunicationsAreRead",
     'AuditSphereOps.Api.Tests.UiPortalContractTests.PortalRequestReads_RecheckRequestAndGrantAfterCommunicationsAreRead(route: "history", mutation: "owner", expectedStatus: Forbidden, expectedCode: "scope.denied")'),
    ("AuditSphereOps.Api.Tests.UiPortalContractTests", "PortalHomeActionsRecheckRequestStateRevisionAndTheReplyOnlyWindow",
     'AuditSphereOps.Api.Tests.UiPortalContractTests.PortalHomeActionsRecheckRequestStateRevisionAndTheReplyOnlyWindow(mutation: "state", initialState: "SENT", triggerTable: "financial_packages", expectedStatus: Conflict)'),
    ("AuditSphereOps.Api.Tests.UiPortalContractTests", "PortalReplyReplayAndReceiptRead_RecheckOwnerAfterOperationLookup",
     "AuditSphereOps.Api.Tests.UiPortalContractTests.PortalReplyReplayAndReceiptRead_RecheckOwnerAfterOperationLookup"),
    ("AuditSphereOps.Api.Tests.UiPortalContractTests", "PortalRequestDetailAndHistory_ReturnCurrentParticipantEvidence",
     "AuditSphereOps.Api.Tests.UiPortalContractTests.PortalRequestDetailAndHistory_ReturnCurrentParticipantEvidence"),
    ("AuditSphereOps.Api.Tests.UiPortalContractTests", "PortalDocuments_RecheckScopeAndContextAfterDeliverableRowsAreRead",
     'AuditSphereOps.Api.Tests.UiPortalContractTests.PortalDocuments_RecheckScopeAndContextAfterDeliverableRowsAreRead(mutation: "grant", expectedStatus: Forbidden, expectedCode: "scope.denied")'),
    ("AuditSphereOps.Api.Tests.UiPortalContractTests", "PortalHomeActionsRecheckRequestStateRevisionAndTheReplyOnlyWindow",
     'AuditSphereOps.Api.Tests.UiPortalContractTests.PortalHomeActionsRecheckRequestStateRevisionAndTheReplyOnlyWindow(mutation: "window", initialState: "UNDER_REVIEW", triggerTable: "commercial_deliverable_bundles", expectedStatus: OK)'),
    ("AuditSphereOps.Api.Tests.UiPortalContractTests", "PortalContracts_RequireCurrentParticipantAndCsrf_AndNeverReturnCapabilityInReads",
     "AuditSphereOps.Api.Tests.UiPortalContractTests.PortalContracts_RequireCurrentParticipantAndCsrf_AndNeverReturnCapabilityInReads"),
    ("AuditSphereOps.Api.Tests.UiPortalContractTests", "PortalDocuments_RecheckScopeAndContextAfterDeliverableRowsAreRead",
     'AuditSphereOps.Api.Tests.UiPortalContractTests.PortalDocuments_RecheckScopeAndContextAfterDeliverableRowsAreRead(mutation: "context", expectedStatus: Conflict, expectedCode: "generation.stale")'),
    ("AuditSphereOps.Api.Tests.UiPortalContractTests", "PortalRequestReads_RecheckRequestAndGrantAfterCommunicationsAreRead",
     'AuditSphereOps.Api.Tests.UiPortalContractTests.PortalRequestReads_RecheckRequestAndGrantAfterCommunicationsAreRead(route: "detail", mutation: "grant", expectedStatus: Forbidden, expectedCode: "scope.denied")'),
    ("AuditSphereOps.Api.Tests.UiPortalContractTests", "PortalHomeActionsRecheckRequestStateRevisionAndTheReplyOnlyWindow",
     'AuditSphereOps.Api.Tests.UiPortalContractTests.PortalHomeActionsRecheckRequestStateRevisionAndTheReplyOnlyWindow(mutation: "grant", initialState: "UNDER_REVIEW", triggerTable: "financial_packages", expectedStatus: Forbidden)'),
    ("AuditSphereOps.Api.Tests.UiPortalContractTests", "PortalRequestReads_RecheckRequestAndGrantAfterCommunicationsAreRead",
     'AuditSphereOps.Api.Tests.UiPortalContractTests.PortalRequestReads_RecheckRequestAndGrantAfterCommunicationsAreRead(route: "detail", mutation: "revision", expectedStatus: Conflict, expectedCode: "generation.stale")'),
    ("AuditSphereOps.Api.Tests.UiPortalContractTests", "PortalRequestReads_RecheckRequestAndGrantAfterCommunicationsAreRead",
     'AuditSphereOps.Api.Tests.UiPortalContractTests.PortalRequestReads_RecheckRequestAndGrantAfterCommunicationsAreRead(route: "detail", mutation: "window", expectedStatus: Conflict, expectedCode: "generation.stale")'),
    ("AuditSphereOps.Api.Tests.UiPortalContractTests", "PortalDocuments_ProjectOnlyTheCurrentClientContextAndRecords",
     "AuditSphereOps.Api.Tests.UiPortalContractTests.PortalDocuments_ProjectOnlyTheCurrentClientContextAndRecords"),
    ("AuditSphereOps.Api.Tests.WorkspaceProvisioningApiTests", "ClientSitePolicyDefaultsEnabledAndCanBeExplicitlyDisabled",
     "AuditSphereOps.Api.Tests.WorkspaceProvisioningApiTests.ClientSitePolicyDefaultsEnabledAndCanBeExplicitlyDisabled"),
    ("AuditSphereOps.Api.Tests.WorkspaceProvisioningApiTests", "ConfigurationChangedDuringMicrosoftCall_OrRevokedAdministrator_PreventsLocalPublication",
     "AuditSphereOps.Api.Tests.WorkspaceProvisioningApiTests.ConfigurationChangedDuringMicrosoftCall_OrRevokedAdministrator_PreventsLocalPublication"),
    ("AuditSphereOps.Api.Tests.WorkspaceProvisioningApiTests", "ExactReviewedTargets_CreateOnce_VerifySeparately_AndRetainActorReasonAndScopeEvidence",
     "AuditSphereOps.Api.Tests.WorkspaceProvisioningApiTests.ExactReviewedTargets_CreateOnce_VerifySeparately_AndRetainActorReasonAndScopeEvidence"),
    ("AuditSphereOps.Api.Tests.WorkspaceProvisioningApiTests", "AdministratorCheckedFirst_UnknownIdsAndOtherFirmsDenied_DedicatedPendingSiteNeverFallsBack",
     "AuditSphereOps.Api.Tests.WorkspaceProvisioningApiTests.AdministratorCheckedFirst_UnknownIdsAndOtherFirmsDenied_DedicatedPendingSiteNeverFallsBack"),
    # The exact receipt lifecycle uses a large standalone API host, while the retained-data
    # downgrade proof invokes EF's migration executor. Keep their full assertions in separate
    # fresh testhost processes so each lifecycle has attributable process-tree telemetry.
    ("AuditSphereOps.Api.Tests.TenantSetupMetadataApiTests", "ExactReviewCsrfReceiptRecoveryAndRevocationAreEnforced",
     "AuditSphereOps.Api.Tests.TenantSetupMetadataApiTests.ExactReviewCsrfReceiptRecoveryAndRevocationAreEnforced"),
    ("AuditSphereOps.Api.Tests.TenantSetupMetadataApiTests", "RetainedTenantSetupMetadataReceiptBlocksMigrationDowngrade",
     "AuditSphereOps.Api.Tests.TenantSetupMetadataApiTests.RetainedTenantSetupMetadataReceiptBlocksMigrationDowngrade"),
})
ISOLATED_API_CASE_CLASSES = frozenset(case[0] for case in ISOLATED_API_CASES)
RSS_LIMIT = 3 * 1024**3
# API test shards retain the 3 GiB threshold as diagnostic telemetry. Crossing it
# warns and records the process tree at peak, but does not terminate the shard.
API_TEST_SHARD_RSS_POLICY = "warning-only"
# The full-history template setup retains a hard 3 GiB owned-process ceiling.
# It runs in a dedicated process so its migration-model allocations cannot overlap
# test-case execution; the regression test remains assigned exactly once among shards.
API_TEMPLATE_WARMUP_RSS_LIMIT = RSS_LIMIT
API_TEMPLATE_WARMUP_MIN_AVAILABLE = 9 * 1024**3
# Exact-source run 48980059493 reproduced OOM inside a single API test while
# EF Core generated the migration target model with a 2 GiB heap cap. A local
# exact-source reproduction reached migration execution at 2.5 GiB and stayed
# below the then-enforced 3 GiB owned-process RSS ceiling.
DOTNET_GC_HEAP_HARD_LIMIT = 5 * 1024**3 // 2
DOTNET_GC_HEAP_HARD_LIMIT_ENV = f"0x{DOTNET_GC_HEAP_HARD_LIMIT:x}"
NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def write(path, value):
    path.write_text(json.dumps(value, indent=2, sort_keys=True) + "\n")


def digest(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def inventory(xunit, vstest):
    require(xunit and vstest, "Empty discovery")
    require(len({x["id"] for x in xunit}) == len(xunit), "Duplicate xUnit ID")
    require(len({x["id"] for x in vstest}) == len(vstest), "Duplicate VSTest ID")
    require(len({x["xunitId"] for x in vstest}) == len(vstest), "Duplicate adapter xUnit ID")
    mapped = {x["xunitId"]: x for x in vstest}
    require(set(mapped) == {x["id"] for x in xunit}, "Discovery sets differ")
    groups = defaultdict(list)
    rows = []
    for x in xunit:
        require(x["kind"] == "Xunit.Sdk.XunitTestCase" and x["skip"] is None,
                "Deferred, custom, error or skipped test case")
        require(type(x.get("caseIsolatable")) is bool, "Missing xUnit collection-fixture metadata")
        v = mapped[x["id"]]
        require(all(v[k] == x[k] for k in ("className", "method", "display")), "Discovery metadata differs")
        require(v["fqn"] == x["className"] + "." + x["method"], "Unexpected method identity")
        require(all(isinstance(x[k], str) and x[k] for k in ("id", "collection", "className", "method", "display")), "Empty identity")
        row = {**v, "xunitId": x["id"], "caseIsolatable": x["caseIsolatable"]}
        groups[x["collection"]].append(row)
        rows.append(row)
    require(len({(r["className"], r["method"], r["display"]) for r in rows}) == len(rows), "Ambiguous TRX identity")
    # xUnit collection GUIDs are per-discovery values. Canonicalize actual membership,
    # never infer collections from class names or source attributes.
    class_groups = defaultdict(set)
    for members in groups.values():
        key = hashlib.sha256("\n".join(sorted(r["xunitId"] for r in members)).encode()).hexdigest()
        for row in members:
            row["collection"] = key
            class_groups[row["className"]].add(key)
    require(all(len(g) == 1 for g in class_groups.values()), "Class split across collections")
    return sorted(rows, key=lambda r: r["id"])


def partition(rows, *, require_case_inventory=False):
    groups = defaultdict(list)
    isolated = set()
    for row in rows:
        groups[row["collection"]].append(row["id"])
        if row.get("className") in ISOLATED_API_CLASSES:
            isolated.add(row["collection"])
    case_rows = [row for row in rows if row.get("className") in ISOLATED_API_CASE_CLASSES]
    if case_rows or require_case_inventory:
        require({(row["className"], row["method"], row["display"]) for row in case_rows} == ISOLATED_API_CASES,
                "Case-isolated test inventory changed; review the exact cases before partitioning")
        require(all(row.get("caseIsolatable") is True for row in case_rows),
                "Cannot split xUnit collection fixtures into per-case processes")
    case_collections = {row["collection"] for row in case_rows}
    for key in case_collections:
        members = [row for row in rows if row["collection"] == key]
        require(len({row["className"] for row in members}) == 1 and
                all(row["className"] in ISOLATED_API_CASE_CLASSES for row in members),
                "Case-isolated xUnit collection includes another class")

    shards, dedicated, current, count = [], [], [], 0
    for key in sorted(groups):
        members = [row for row in rows if row["collection"] == key]
        group = sorted(groups[key])
        if key in case_collections:
            dedicated.extend([[row["id"]] for row in sorted(members, key=lambda row: row["id"])])
            continue
        require(0 < len(group) <= MAX_ROWS, "Collection exceeds bounded shard size; never split fixtures")
        if key in isolated:
            dedicated.append(group)
            continue
        if current and (len(current) + len(group) > MAX_ROWS or count == MAX_COLLECTIONS):
            shards.append(sorted(current))
            current, count = [], 0
        current.extend(group)
        count += 1
    if current:
        shards.append(sorted(current))
    shards.extend(dedicated)
    require(shards and all(shards), "Empty shard assignment")
    require(Counter(i for s in shards for i in s) == Counter(r["id"] for r in rows), "Invalid exact partition")
    return shards


def reconcile(path, expected, rows):
    require(expected and len(set(expected)) == len(expected), "Empty/duplicate result assignment")
    root = ET.parse(path).getroot()
    results = root.findall("t:Results/t:UnitTestResult", NS)
    definitions = root.findall("t:TestDefinitions/t:UnitTest", NS)
    entries = root.findall("t:TestEntries/t:TestEntry", NS)
    for container, children in (("Results", results), ("TestDefinitions", definitions), ("TestEntries", entries)):
        nodes = root.findall("t:" + container, NS)
        require(len(nodes) == 1 and len(nodes[0]) == len(children), "Unexpected TRX structure")
    executions = [r.get("executionId") for r in results]
    require(all(executions) and len(set(executions)) == len(executions), "Missing/duplicate execution ID")
    require(Counter((e.get("testId"), e.get("executionId")) for e in entries) ==
            Counter((r.get("testId"), r.get("executionId")) for r in results), "TRX entries differ")
    require(Counter(r.get("testId") for r in results) == Counter(expected), "TRX result IDs differ")
    require(Counter(d.get("id") for d in definitions) == Counter(expected), "TRX definition IDs differ")
    mapped = {r["id"]: r for r in rows}
    definitions = {d.get("id"): d for d in definitions}
    for result in results:
        require(result.get("outcome") == "Passed", "Non-passing TRX outcome")
        definition = definitions[result.get("testId")]
        row = mapped[result.get("testId")]
        method = definition.find("t:TestMethod", NS)
        execution = definition.find("t:Execution", NS)
        require(method is not None and execution is not None, "Incomplete test definition")
        require(method.get("className") == row["className"] and method.get("name") == row["method"], "TRX method differs")
        require(result.get("testName") == row["display"] and definition.get("name") == row["display"], "TRX display differs")
        require(result.get("executionId") == execution.get("id"), "TRX execution differs")
    summaries = root.findall("t:ResultSummary", NS)
    require(len(summaries) == 1, "Ambiguous TRX summary")
    summary = summaries[0]
    require(summary is not None and summary.get("outcome") == "Completed", "TRX run not completed")
    counter_nodes = summary.findall("t:Counters", NS)
    require(len(counter_nodes) == 1, "Ambiguous TRX counters")
    counters = counter_nodes[0]
    require(counters is not None, "Missing counters")
    for key, value in counters.attrib.items():
        require(int(value) == (len(expected) if key in {"total", "executed", "passed"} else 0), "Inconsistent TRX counters")
    require(all(counters.get(k) == str(len(expected)) for k in ("total", "executed", "passed")), "Missing TRX counts")
    require(not root.findall(".//t:RunInfo[@outcome='Error']", NS), "TRX run error")
    events = json.loads(path.with_name("events.json").read_text())
    require(events["complete"] is True and events["errors"] == [] and type(events["total"]) is int and
            events["total"] == len(expected), "Runner aborted/error/incomplete")
    require(Counter(r["id"] for r in events["results"]) == Counter(expected), "Runner event IDs differ")
    require(all(r["outcome"] == "Passed" for r in events["results"]), "Runner event failed/skipped")



def validate_template_warmups(output, warmups, rows, *, group=None):
    """Validate per-runner database setup without counting it as a test result."""
    require(isinstance(warmups, list), "Missing PostgreSQL template warmup evidence")
    if group is not None:
        expected_warmup_groups = [group]
    elif len(warmups) == 1 and isinstance(warmups[0], dict) and warmups[0].get("runnerGroup") is None:
        expected_warmup_groups = [None]
    else:
        expected_warmup_groups = [0, 1]
    require(len(warmups) == len(expected_warmup_groups), "Incomplete PostgreSQL template warmup evidence")
    warmup_identity = (
        "AuditSphereOps.Api.Tests.ApiTestDatabaseTemplateWarmupTests",
        "CompleteMigrationTemplateClonesAllAppliedMigrations",
        "AuditSphereOps.Api.Tests.ApiTestDatabaseTemplateWarmupTests.CompleteMigrationTemplateClonesAllAppliedMigrations",
    )
    warmup_rows = [row for row in rows if (row["className"], row["method"], row["display"]) == warmup_identity]
    require(len(warmup_rows) == 1, "Database-template warmup inventory differs")
    expected_paths = set()
    for item, expected_group in zip(warmups, expected_warmup_groups, strict=True):
        artifact = "template-warmup-all" if expected_group is None else f"template-warmup-group-{expected_group}"
        require(isinstance(item, dict) and item.get("artifact") == artifact and
                item.get("runnerGroup") == expected_group and
                item.get("regressionTestId") == warmup_rows[0]["id"] and
                item.get("rssLimitBytes") == API_TEMPLATE_WARMUP_RSS_LIMIT and
                item.get("groupDrained") is True and type(item.get("peakRssBytes")) is int and
                0 < item["peakRssBytes"] <= API_TEMPLATE_WARMUP_RSS_LIMIT and
                type(item.get("seconds")) in (int, float) and math.isfinite(item["seconds"]) and
                0 < item["seconds"] <= 20 * 60, "Invalid PostgreSQL template warmup counters")
        warmup_directory = output / artifact
        require(warmup_directory.is_dir() and not warmup_directory.is_symlink(),
                "Missing PostgreSQL template warmup artifact")
        setup_path = warmup_directory / "setup.json"
        warmup_exit = output / (artifact + ".exit.json")
        require(all(path.is_file() and not path.is_symlink() for path in (setup_path, warmup_exit)),
                "Incomplete PostgreSQL template setup files")
        setup = json.loads(setup_path.read_text())
        migration_digest = setup.get("migrationSetSha256")
        require(setup.get("status") == "PASSED" and type(setup.get("migrationCount")) is int and
                setup["migrationCount"] > 0 and isinstance(migration_digest, str) and
                len(migration_digest) == 64 and all(c in "0123456789abcdef" for c in migration_digest) and
                digest(setup_path) == item.get("setupSha256"),
                "PostgreSQL template setup result/digest differs")
        require(item.get("migrationCount") == setup["migrationCount"] and
                item.get("migrationSetSha256") == migration_digest,
                "PostgreSQL template migration inventory differs")
        outcome = json.loads(warmup_exit.read_text())
        require(outcome["exit"] == 0 and outcome["reason"] is None and outcome["groupDrained"] is True and
                outcome["rssLimitBytes"] == API_TEMPLATE_WARMUP_RSS_LIMIT and
                outcome["rssEnforced"] is True and
                type(outcome["processGroup"]) is int and outcome["processGroup"] > 0 and
                outcome["peakRssBytes"] == item["peakRssBytes"],
                "PostgreSQL template warmup process outcome differs")
    return expected_paths


def retained_count(directory, repository, source_sha, run_id, run_attempt, *,
                   expected_sdk, expected_target_framework, group=None):
    """Reconcile one downloaded API artifact using the same discovery/result owners.

    Only the canonical manifest-assigned shard paths contribute. Extra TRXs, partial
    coverage, stale source/build identity or inconsistent callbacks refuse aggregation.
    This reads evidence only; it never discovers or executes tests.
    """
    require(directory.is_dir() and not directory.is_symlink(), "Linked/missing API artifact root")
    output = directory / "api-shards"
    def read(name):
        path = output / name
        require(path.is_file() and not path.is_symlink() and path.stat().st_size <= 32 * 1024**2,
                "Missing, linked or oversized shard evidence")
        return json.loads(path.read_text())

    require(output.is_dir() and not output.is_symlink(), "Missing canonical API shard evidence")
    require(not any(p.is_symlink() for p in directory.rglob("*")), "Linked API artifact evidence")
    coverage, source = read("coverage.json"), read("source.json")
    require(coverage["status"] == "PASSED" and coverage["source"] == source_sha, "Incomplete/stale API coverage")
    source_schema = source.get("schemaVersion")
    require(type(source_schema) is int and source_schema in (1, 2) and source["repository"] == repository and
            source["resolvedCommit"] == source_sha and type(source["runId"]) is int and source["runId"] == run_id and
            type(source["runAttempt"]) is int and 1 <= source["runAttempt"] <= run_attempt and
            source["artifactName"] == f"release-verification-test-build-{source_sha}-{run_id}-api" and
            source["project"] == "tests/AuditSphereOps.Api.Tests/AuditSphereOps.Api.Tests.csproj" and
            source["assembly"] == "AuditSphereOps.Api.Tests" and source["configuration"] == "Release" and
            source["targetFramework"] == expected_target_framework and source["operatingSystem"] == "Linux" and
            source["dotnetSdk"] == coverage["sdk"] == expected_sdk, "Unbound API build evidence")
    if source_schema == 2:
        host_artifacts = source.get("hostArtifacts")
        host_output_sha256 = source.get("hostOutputSha256")
        require(type(host_artifacts) is list and type(host_output_sha256) is dict and
                all(type(host) is dict and isinstance(host.get("assembly"), str) and host["assembly"]
                    for host in host_artifacts), "Invalid API host output provenance")
        host_assemblies = [host["assembly"] for host in host_artifacts]
        require(len(host_assemblies) == len(set(host_assemblies)) and
                set(host_output_sha256) == set(host_assemblies), "API host output provenance differs")
        def valid_sha256(value):
            return isinstance(value, str) and len(value) == 64 and all(c in "0123456789abcdef" for c in value)
        require(all(type(output_hashes) is dict and set(output_hashes) == {"dll", "depsJson"} and
                    valid_sha256(output_hashes["dll"]) and valid_sha256(output_hashes["depsJson"])
                    for output_hashes in host_output_sha256.values()), "Invalid API host output digests")
    rows = inventory(read("xunit.json"), read("vstest.json"))
    assignments = partition(rows, require_case_inventory=True)
    require(rows == read("inventory.json") and assignments == read("assignments.json"), "Discovery/assignment evidence differs")
    if group is None:
        require("group" not in coverage, "Partial API evidence cannot satisfy the release gate")
        indices = list(range(len(assignments)))
    else:
        require(type(coverage.get("group")) is int and coverage["group"] == group and
                type(coverage.get("workerAttempt")) is int and
                source["runAttempt"] <= coverage["workerAttempt"] <= run_attempt, "Unbound API runner group")
        indices = list(range(group, len(assignments), RUNNER_GROUPS))
    expected_counts = {"discovered": len(rows), "collections": len({r["collection"] for r in rows}),
                       "concurrency": 1, "maxRowsPerShard": MAX_ROWS,
                       "maxCollectionsPerShard": MAX_COLLECTIONS, "rssLimitBytes": RSS_LIMIT,
                       "caseIsolatedCases": len(ISOLATED_API_CASES),
                       "dotnetGcHeapHardLimitBytes": DOTNET_GC_HEAP_HARD_LIMIT}
    require(all(type(coverage[k]) is int and coverage[k] == v for k, v in expected_counts.items()),
            "Invalid API coverage counters/limits")
    require(coverage.get("testShardRssPolicy") == API_TEST_SHARD_RSS_POLICY and
            coverage.get("templateWarmupRssPolicy") == "enforced",
            "Invalid API shard/warmup RSS policy evidence")
    require(isinstance(coverage["shards"], list) and len(coverage["shards"]) == len(indices), "Incomplete shard list")
    expected_paths = {output / f"shard-{i:03}" / "results.trx" for i in indices}
    warmups = coverage.get("templateWarmups")
    expected_paths |= validate_template_warmups(output, warmups, rows, group=group)
    require(set(directory.rglob("*.trx")) == expected_paths, "Unexpected/missing API TRX paths")
    require({p.name for p in output.glob("shard-*") if p.is_dir()} ==
            {f"shard-{i:03}" for i in indices}, "Unexpected shard directories")
    elapsed = sum(item["seconds"] for item in warmups)
    for index, item in zip(indices, coverage["shards"], strict=True):
        ids = assignments[index]
        shard = output / f"shard-{index:03}"
        require(not shard.is_symlink() and read(f"shard-{index:03}/ids.json") == ids, "Shard assignment differs")
        require(type(item["index"]) is int and item["index"] == index and
                type(item["passed"]) is int and item["passed"] == len(ids), "Shard counters differ")
        for name, key in (("results.trx", "trxSha256"), ("events.json", "eventsSha256")):
            path = shard / name
            require(path.is_file() and not path.is_symlink() and digest(path) == item[key], "Shard evidence digest differs")
        reconcile(shard / "results.trx", ids, rows)
        outcome = read(f"shard-{index:03}.exit.json")
        require(type(outcome["exit"]) is int and outcome["exit"] == 0 and outcome["reason"] is None and
                outcome["groupDrained"] is True and type(outcome["peakRssBytes"]) is int and
                outcome["peakRssBytes"] >= 0 and outcome["rssLimitBytes"] == RSS_LIMIT and
                outcome["rssPolicy"] == API_TEST_SHARD_RSS_POLICY and
                outcome["rssThresholdExceeded"] is (outcome["peakRssBytes"] > RSS_LIMIT) and
                outcome["rssEnforced"] is False and
                type(outcome["processGroup"]) is int and outcome["processGroup"] > 0,
                "Shard execution/cleanup/resource telemetry evidence failed")
        breakdown = outcome.get("memoryBreakdown")
        if outcome["peakRssBytes"] > 0:
            require(isinstance(breakdown, dict) and type(breakdown.get("processCount")) is int and
                    breakdown["processCount"] > 0 and isinstance(breakdown.get("topProcesses"), list) and
                    1 <= len(breakdown["topProcesses"]) <= min(8, breakdown["processCount"]),
                    "Missing API shard peak process accounting")
            top_processes = breakdown["topProcesses"]
            require(all(isinstance(process, dict) and type(process.get("pid")) is int and process["pid"] > 0 and
                        type(process.get("rssBytes")) is int and process["rssBytes"] >= 0 and
                        type(process.get("leader")) is bool for process in top_processes) and
                    len({process["pid"] for process in top_processes}) == len(top_processes) and
                    all(top_processes[i]["rssBytes"] >= top_processes[i + 1]["rssBytes"]
                        for i in range(len(top_processes) - 1)),
                    "Invalid API shard peak process accounting")
        if outcome["rssThresholdExceeded"]:
            require(sum(process["rssBytes"] for process in breakdown["topProcesses"]) >= RSS_LIMIT or
                    breakdown["processCount"] > len(breakdown["topProcesses"]),
                    "API shard RSS crossing lacks process-tree evidence")
        require(item.get("peakRssBytes") == outcome["peakRssBytes"] and
                item.get("rssLimitBytes") == RSS_LIMIT and
                item.get("rssPolicy") == API_TEST_SHARD_RSS_POLICY and
                item.get("rssThresholdExceeded") is outcome["rssThresholdExceeded"],
                "Shard resource telemetry summary differs")
        seconds = outcome["seconds"]
        require(type(seconds) in (int, float) and math.isfinite(seconds) and 0 <= seconds <= 21 * 60 + 30,
                "Invalid shard elapsed time")
        elapsed += seconds
    # bounded() allows up to ten seconds to reap plus ten to drain; retain a
    # thirty-second cleanup/sampling margin, not an unbounded deadline exemption.
    require(elapsed <= 150 * 60 + 30, "Aggregate shard deadline exceeded")
    binary_hashes = read("binary-hashes.json")
    def sha256(value):
        return isinstance(value, str) and len(value) == 64 and all(c in "0123456789abcdef" for c in value)
    required = {"AuditSphereOps.Api.Tests" + suffix for suffix in (".dll", ".pdb", ".deps.json", ".runtimeconfig.json")} | {"xunit.runner.json"}
    require(isinstance(binary_hashes, dict) and required <= set(binary_hashes) and
            all(isinstance(k, str) and k and not Path(k).is_absolute() and ".." not in Path(k).parts and
                "\\" not in k and sha256(v) for k, v in binary_hashes.items()), "Invalid API binary manifest")
    require(digest(output / "binary-hashes.json") == coverage["binaryManifestSha256"], "Binary manifest digest differs")
    helpers = coverage["helpers"]
    require(isinstance(helpers, dict) and set(helpers) == {"Discover.cs", "VsDiscover.cs"}, "Missing retained helper identities")
    for name, expected in helpers.items():
        path = output / "helper-source" / name
        require(sha256(expected) and path.is_file() and digest(path) == expected, "Retained helper digest differs")
    for name, reason in (("deadline", "Deadline"), ("cancel", "Synthetic cancellation"), ("leader-exit", None)):
        outcome = read(f"supervisor-checks/{name}.exit.json")
        seconds = outcome["seconds"]
        require(type(seconds) in (int, float) and math.isfinite(seconds) and 0 <= seconds <= 35,
                "Invalid Linux self-check elapsed time")
        require(type(outcome["exit"]) is int and (outcome["exit"] == 0 if reason is None else outcome["exit"] != 0) and
                outcome["reason"] == reason and outcome["groupDrained"] is True, "Linux ownership self-check failed")
    return sum(len(assignments[i]) for i in indices)


def aggregate_groups(root, output, repository, source, run_id, attempt, *, expected_sdk, expected_target_framework):
    """Verify each isolated runner, then produce the existing canonical API evidence."""
    names = [f"api-runner-group-{i}" for i in range(RUNNER_GROUPS)]
    require({p.name for p in root.iterdir()} == set(names), "Missing or extra API runner group")
    toolchain = dict(expected_sdk=expected_sdk, expected_target_framework=expected_target_framework)
    common = ("source.json", "inventory.json", "assignments.json", "binary-hashes.json")
    identity = None
    manifests = []
    for group, name in enumerate(names):
        directory = root / name
        retained_count(directory, repository, source, run_id, attempt, group=group, **toolchain)
        evidence = directory / "api-shards"
        manifest = json.loads((evidence / "coverage.json").read_text())
        actual = ([json.loads((evidence / n).read_text()) for n in common],
                  manifest["helpers"], manifest["runnerHashes"], manifest["dotnetHostSha256"])
        if identity is None:
            identity = actual
        require(actual == identity, "API runner discovery, source or binaries differ")
        manifests.append(manifest)
    first = root / names[0] / "api-shards"
    target = output / "api-shards"
    target.mkdir(parents=True, exist_ok=False)
    for name in (*common, "xunit.json", "vstest.json"):
        shutil.copyfile(first / name, target / name)
    for name in ("helper-source", "supervisor-checks"):
        shutil.copytree(first / name, target / name)
    for name, manifest in zip(names, manifests, strict=True):
        warmup = manifest["templateWarmups"][0]
        warmup_artifact = warmup["artifact"]
        shutil.copytree(root / name / "api-shards" / warmup_artifact, target / warmup_artifact)
        for suffix in (".log", ".exit.json"):
            shutil.copyfile(root / name / "api-shards" / (warmup_artifact + suffix),
                            target / (warmup_artifact + suffix))
        for item in manifest["shards"]:
            label = f"shard-{item['index']:03}"
            evidence = root / name / "api-shards"
            shutil.copytree(evidence / label, target / label)
            shutil.copyfile(evidence / (label + ".exit.json"), target / (label + ".exit.json"))
    complete = {k: v for k, v in manifests[0].items() if k not in {"group", "workerAttempt", "shards"}}
    complete["shards"] = sorted((item for m in manifests for item in m["shards"]), key=lambda s: s["index"])
    complete["templateWarmups"] = [item for manifest in manifests for item in manifest["templateWarmups"]]
    write(target / "coverage.json", complete)
    return retained_count(output, repository, source, run_id, attempt, **toolchain)


def process_group_entry(stat, pgid, page_size):
    fields = stat.rsplit(")", 1)[1].split()
    if int(fields[2]) == pgid:
        return int(fields[21]) * page_size, fields[0] != "Z"
    return None


def dotnet_process_environment(base, dotnet_root):
    return {**base, "DOTNET_ROOT": str(dotnet_root),
            "DOTNET_GCHeapHardLimit": DOTNET_GC_HEAP_HARD_LIMIT_ENV}


def group_state(pgid, sample=None):
    """Linux runner only; count every member of our owned process group."""
    total, alive = 0, []
    page_size = os.sysconf("SC_PAGE_SIZE")
    for proc in Path("/proc").glob("[0-9]*"):
        try:
            entry = process_group_entry((proc / "stat").read_text(), pgid, page_size)
            if entry is not None:
                rss, running = entry
                pid = int(proc.name)
                total += rss
                if running:
                    alive.append(pid)
                if sample is not None:
                    sample.append({"pid": pid, "rssBytes": rss, "leader": pid == pgid})
        except (FileNotFoundError, ProcessLookupError):
            pass
    return total, alive


def bounded(command, log, timeout, env, *, rss_limit=RSS_LIMIT, enforce_rss=True, rss_policy=None):
    require(Path("/proc/self/stat").exists(), "Bounded runner requires Linux /proc")
    require(rss_policy is None or (not enforce_rss and rss_policy == API_TEST_SHARD_RSS_POLICY),
            "Invalid non-enforcing RSS policy")
    start = time.monotonic()
    with log.open("w") as stream:
        stream.write(json.dumps(command) + "\n")
        stream.flush()
        process = subprocess.Popen(command, stdout=stream, stderr=subprocess.STDOUT, env=env, start_new_session=True)
        reason, peak, drained = None, 0, False
        memory_breakdown = None
        threshold_warned = False
        try:
            while process.poll() is None:
                sample = []
                rss, _ = group_state(process.pid, sample)
                if rss > peak:
                    peak = rss
                    memory_breakdown = {
                        "processCount": len(sample),
                        "topProcesses": sorted(sample, key=lambda row: (-row["rssBytes"], row["pid"]))[:8],
                    }
                if rss > rss_limit and enforce_rss:
                    reason = "RSS limit"
                    break
                if rss > rss_limit and not threshold_warned:
                    warning = {"event": "api-test-shard-rss-threshold-exceeded",
                               "rssPolicy": rss_policy, "rssLimitBytes": rss_limit,
                               "observedRssBytes": rss}
                    stream.write("::warning::API test shard crossed its 3 GiB RSS telemetry threshold; continuing with full test/result gates.\n")
                    stream.write(json.dumps(warning, sort_keys=True) + "\n")
                    stream.flush()
                    print("::warning::API test shard crossed the 3 GiB RSS telemetry threshold; the shard continues and all test/result gates remain required.",
                          file=sys.stderr, flush=True)
                    threshold_warned = True
                if time.monotonic() - start > timeout:
                    reason = "Deadline"
                    break
                time.sleep(0.25)
        except BaseException as error:
            reason = str(error) or type(error).__name__
            raise
        finally:
            # Only the session/process group created by this exact Popen is owned.
            # Kill even after leader exit to prevent inherited testhosts surviving.
            handlers = {sig: signal.signal(sig, signal.SIG_IGN) for sig in (signal.SIGTERM, signal.SIGINT)}
            try:
                try:
                    os.killpg(process.pid, signal.SIGKILL)
                except ProcessLookupError:
                    pass
                process.wait(timeout=10)
                cleanup_deadline = time.monotonic() + 10
                while time.monotonic() < cleanup_deadline:
                    _, alive = group_state(process.pid)
                    if not alive:
                        drained = True
                        break
                    time.sleep(0.1)
            except BaseException as error:
                reason = f"{reason or ''} Cleanup: {error}"
                raise
            finally:
                write(log.with_suffix(".exit.json"), {"exit": process.returncode, "reason": reason, "peakRssBytes": peak,
                                                      "rssLimitBytes": rss_limit, "rssEnforced": enforce_rss,
                                                      "rssThresholdExceeded": peak > rss_limit,
                                                      **({"rssPolicy": rss_policy} if rss_policy is not None else {}),
                                                      "seconds": time.monotonic() - start, "processGroup": process.pid,
                                                      "groupDrained": drained,
                                                      **({"memoryBreakdown": memory_breakdown} if memory_breakdown is not None else {})})
                for sig, handler in handlers.items():
                    signal.signal(sig, handler)
        require(reason is None and process.returncode == 0 and drained,
                f"Command failed: {log.name} ({reason}, exit {process.returncode}, drained {drained})")


def verify_linux_supervisor(output):
    """Mandatory real-platform containment checks; no API fixtures or skipped fallback."""
    require(Path("/proc/self/stat").exists(), "Linux supervisor verification requires /proc")
    checks = output / "supervisor-checks"
    checks.mkdir()
    sleeper = [sys.executable, "-c", "import time; time.sleep(30)"]
    try:
        bounded(sleeper, checks / "deadline.log", 0.3, os.environ.copy())
        raise ValueError("Supervisor failed to enforce deadline")
    except ValueError:
        result = json.loads((checks / "deadline.exit.json").read_text())
        require(result["reason"] == "Deadline" and result["groupDrained"] is True and result["exit"] != 0,
                "Deadline containment self-check failed")
    def cancel(signum, frame):
        raise InterruptedError("Synthetic cancellation")
    old = signal.signal(signal.SIGALRM, cancel)
    signal.setitimer(signal.ITIMER_REAL, 0.3)
    try:
        try:
            bounded(sleeper, checks / "cancel.log", 5, os.environ.copy())
            raise ValueError("Supervisor failed cancellation")
        except InterruptedError:
            result = json.loads((checks / "cancel.exit.json").read_text())
            require(result["reason"] == "Synthetic cancellation" and result["groupDrained"] is True,
                    "Cancellation containment self-check failed")
    finally:
        signal.setitimer(signal.ITIMER_REAL, 0)
        signal.signal(signal.SIGALRM, old)
    bounded([sys.executable, "-c", "import os,time; pid=os.fork(); time.sleep(30) if pid == 0 else None"],
            checks / "leader-exit.log", 5, os.environ.copy())


def run(args):
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=False)
    manifest = {"status": "FAILED", "shards": [], "source": args.source}
    try:
        verify_linux_supervisor(output)
        require(subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip() == args.source, "Source SHA differs")
        require(not subprocess.check_output(["git", "status", "--porcelain", "--untracked-files=no"], text=True).strip(), "Dirty tracked source")
        source = json.loads(args.provenance.read_text())
        require(source["resolvedCommit"] == args.source and str(source["runId"]) == os.environ["GITHUB_RUN_ID"] and
                source["assembly"] == "AuditSphereOps.Api.Tests", "Unbound artifact")
        shutil.copyfile(args.provenance, output / "source.json")
        dotnet = Path(shutil.which("dotnet")).resolve()
        version = json.loads(Path("global.json").read_text())["sdk"]["version"]
        require(subprocess.check_output([str(dotnet), "--version"], text=True).strip() == version, "Wrong SDK")
        sdk = dotnet.parent / "sdk" / version
        binary = args.assembly.resolve().parent
        config = json.loads((binary / "xunit.runner.json").read_text())
        require(config == {"$schema": "https://xunit.net/schema/current/xunit.runner.schema.json", "diagnosticMessages": False,
                           "parallelizeAssembly": False, "parallelizeTestCollections": True, "maxParallelThreads": 2}, "Runner config changed; review discovery compatibility")
        hashes = {str(p.relative_to(binary)): digest(p) for p in sorted(binary.rglob("*")) if p.is_file()}
        write(output / "binary-hashes.json", hashes)
        manifest["binaryManifestSha256"] = digest(output / "binary-hashes.json")
        manifest["sdk"] = version
        manifest["runnerHashes"] = {p.name: digest(p) for p in sdk.glob("*TestPlatform*.dll")}
        manifest["dotnetHostSha256"] = digest(dotnet)
        env = dotnet_process_environment(os.environ, dotnet.parent)
        def command(cmd, name, timeout=240, *, rss_limit=RSS_LIMIT, enforce_rss=True, rss_policy=None):
            bounded(cmd, output / (name + ".log"), timeout, env, rss_limit=rss_limit,
                    enforce_rss=enforce_rss, rss_policy=rss_policy)
        # SDK targeting pack chosen by its bundled framework version, not newest installed.
        runtime = json.loads((sdk / "dotnet.runtimeconfig.json").read_text())["runtimeOptions"]
        require(source["targetFramework"] == runtime["tfm"], "Artifact target differs from the pinned SDK runtime")
        ref = dotnet.parent / "packs/Microsoft.NETCore.App.Ref" / runtime["framework"]["version"] / "ref" / runtime["tfm"]
        require(ref.is_dir(), "Matching SDK targeting pack missing")
        common = [str(dotnet), str(sdk / "Roslyn/bincore/csc.dll"), "-nologo", "-target:exe", "-nullable:enable", "-nowarn:1701"] + ["-r:" + str(p) for p in sorted(ref.glob("*.dll"))]
        helpers = Path(__file__).parent / "api-test-shards"
        retained_sources = output / "helper-source"
        retained_sources.mkdir()
        for path in [Path(__file__), *helpers.glob("*.cs")]:
            shutil.copyfile(path, retained_sources / path.name)
        for name, refs in [("Discover", [binary / p for p in ("xunit.abstractions.dll", "xunit.core.dll", "xunit.execution.dotnet.dll")]),
                           ("VsDiscover", [sdk / p for p in ("Microsoft.TestPlatform.VsTestConsole.TranslationLayer.dll", "Microsoft.VisualStudio.TestPlatform.ObjectModel.dll")])]:
            command(common + ["-r:" + str(p) for p in refs] + ["-out:" + str(output / (name + ".dll")), str(helpers / (name + ".cs"))], "compile-" + name)
        manifest["helpers"] = {p.name: digest(p) for p in helpers.glob("*.cs")}
        base = [str(dotnet), "exec", "--runtimeconfig", str(args.assembly.resolve().with_suffix(".runtimeconfig.json"))]
        command(base + ["--depsfile", str(args.assembly.resolve().with_suffix(".deps.json")), str(output / "Discover.dll"), str(args.assembly.resolve()), str(output / "xunit.json")], "discover-xunit")
        vs = base + [str(output / "VsDiscover.dll"), str(sdk), str(args.assembly.resolve()), str(output / "vstest.json")]
        command(vs, "discover-vstest")
        rows = inventory(json.loads((output / "xunit.json").read_text()), json.loads((output / "vstest.json").read_text()))
        shards = partition(rows, require_case_inventory=True)
        write(output / "inventory.json", rows)
        write(output / "assignments.json", shards)
        warmup_identity = (
            "AuditSphereOps.Api.Tests.ApiTestDatabaseTemplateWarmupTests",
            "CompleteMigrationTemplateClonesAllAppliedMigrations",
            "AuditSphereOps.Api.Tests.ApiTestDatabaseTemplateWarmupTests.CompleteMigrationTemplateClonesAllAppliedMigrations",
        )
        warmup_rows = [row for row in rows
                       if (row["className"], row["method"], row["display"]) == warmup_identity]
        require(len(warmup_rows) == 1, "Database-template warmup test is missing or ambiguous")
        warmup_row = warmup_rows[0]
        warmup_artifact = "template-warmup-all" if args.group is None else f"template-warmup-group-{args.group}"
        warmup_directory = output / warmup_artifact
        warmup_directory.mkdir()
        setup_path = warmup_directory / "setup.json"
        available_kib = None
        for line in Path("/proc/meminfo").read_text().splitlines():
            fields = line.split()
            if fields[:1] == ["MemAvailable:"] and len(fields) >= 2 and fields[1].isdigit():
                available_kib = int(fields[1])
                break
        require(available_kib is not None and available_kib * 1024 >= API_TEMPLATE_WARMUP_MIN_AVAILABLE,
                "Insufficient host available memory to prepare the PostgreSQL migration template")
        warmup_started = time.monotonic()
        command(vs + ["--warmup-template", str(setup_path)], warmup_artifact,
                20 * 60, rss_limit=API_TEMPLATE_WARMUP_RSS_LIMIT)
        warmup_seconds = time.monotonic() - warmup_started
        setup = json.loads(setup_path.read_text())
        warmup_exit = json.loads(output.joinpath(warmup_artifact + ".exit.json").read_text())
        require(warmup_exit["exit"] == 0 and warmup_exit["reason"] is None and
                warmup_exit["groupDrained"] is True and
                warmup_exit["rssLimitBytes"] == API_TEMPLATE_WARMUP_RSS_LIMIT and
                0 < warmup_exit["peakRssBytes"] <= API_TEMPLATE_WARMUP_RSS_LIMIT,
                "PostgreSQL template warmup process evidence is incomplete")
        require(setup.get("status") == "PASSED" and type(setup.get("migrationCount")) is int and
                setup["migrationCount"] > 0 and isinstance(setup.get("migrationSetSha256"), str) and
                len(setup["migrationSetSha256"]) == 64 and
                all(c in "0123456789abcdef" for c in setup["migrationSetSha256"]),
                "PostgreSQL template warmup result is incomplete")
        manifest["templateWarmups"] = [{
            "artifact": warmup_artifact,
            "regressionTestId": warmup_row["id"],
            "runnerGroup": args.group,
            "seconds": warmup_seconds,
            "peakRssBytes": warmup_exit["peakRssBytes"],
            "rssLimitBytes": API_TEMPLATE_WARMUP_RSS_LIMIT,
            "groupDrained": warmup_exit["groupDrained"],
            "migrationCount": setup["migrationCount"],
            "migrationSetSha256": setup["migrationSetSha256"],
            "setupSha256": digest(setup_path),
        }]
        manifest.update({"discovered": len(rows), "collections": len({r["collection"] for r in rows}), "concurrency": 1,
                         "maxRowsPerShard": MAX_ROWS, "maxCollectionsPerShard": MAX_COLLECTIONS,
                         "rssLimitBytes": RSS_LIMIT, "testShardRssPolicy": API_TEST_SHARD_RSS_POLICY,
                         "templateWarmupRssPolicy": "enforced",
                         "caseIsolatedCases": len(ISOLATED_API_CASES),
                         "dotnetGcHeapHardLimitBytes": DOTNET_GC_HEAP_HARD_LIMIT})
        deadline = time.monotonic() + 150 * 60
        if args.group is not None:
            manifest.update(group=args.group, workerAttempt=int(os.environ["GITHUB_RUN_ATTEMPT"]))
        indices = range(len(shards)) if args.group is None else range(args.group, len(shards), RUNNER_GROUPS)
        for index in indices:
            ids = shards[index]
            require(time.monotonic() < deadline, "Aggregate deadline")
            shard = output / f"shard-{index:03}"
            shard.mkdir()
            write(shard / "ids.json", ids)
            require(all(digest(binary / p) == h for p, h in hashes.items()), "Binaries changed before shard")
            command(vs + [str(shard / "ids.json"), str(shard)], f"shard-{index:03}",
                    min(21 * 60, deadline - time.monotonic()), enforce_rss=False,
                    rss_policy=API_TEST_SHARD_RSS_POLICY)
            outcome = json.loads(output.joinpath(f"shard-{index:03}.exit.json").read_text())
            reconcile(shard / "results.trx", ids, rows)
            manifest["shards"].append({"index": index, "passed": len(ids), "trxSha256": digest(shard / "results.trx"),
                                       "eventsSha256": digest(shard / "events.json"),
                                       "peakRssBytes": outcome["peakRssBytes"],
                                       "rssLimitBytes": RSS_LIMIT, "rssPolicy": API_TEST_SHARD_RSS_POLICY,
                                       "rssThresholdExceeded": outcome["rssThresholdExceeded"]})
            write(output / "coverage.json", manifest)
        require(all(digest(binary / p) == h for p, h in hashes.items()), "Binaries changed after execution")
        require(sum(s["passed"] for s in manifest["shards"]) == sum(len(shards[i]) for i in indices), "Incomplete aggregate")
        manifest["status"] = "PASSED"
    except BaseException as error:
        manifest["error"] = str(error)
        raise
    finally:
        write(output / "coverage.json", manifest)


if __name__ == "__main__":
    def interrupted(signum, frame):
        raise InterruptedError(f"Signal {signum}")
    signal.signal(signal.SIGTERM, interrupted)
    signal.signal(signal.SIGINT, interrupted)
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--assembly", type=Path, required=True)
    parser.add_argument("--provenance", type=Path, required=True)
    parser.add_argument("--source", required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--group", type=int, choices=range(RUNNER_GROUPS))
    run(parser.parse_args())
