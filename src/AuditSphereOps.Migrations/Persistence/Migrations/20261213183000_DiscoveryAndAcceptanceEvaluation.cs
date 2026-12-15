using System;
using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuditSphereOps.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AuditSphereDbContext))]
[Migration("20261213183000_DiscoveryAndAcceptanceEvaluation")]
public partial class DiscoveryAndAcceptanceEvaluation : Migration
{
  protected override void Up(MigrationBuilder migrationBuilder)
  {
    migrationBuilder.AddColumn<Guid>(
      name: "scoring_rule_set_revision_id",
      table: "acceptance_decisions",
      type: "uuid",
      nullable: true);

    migrationBuilder.AddColumn<string>(
      name: "answer_state",
      table: "evaluation_responses",
      type: "character varying(20)",
      maxLength: 20,
      nullable: false,
      defaultValue: "ANSWERED");

    migrationBuilder.AddColumn<string>(
      name: "applicability_reason",
      table: "evaluation_responses",
      type: "character varying(2000)",
      maxLength: 2000,
      nullable: true);

    migrationBuilder.DropCheckConstraint(
      name: "ck_evaluation_response_values",
      table: "evaluation_responses");

    migrationBuilder.AddCheckConstraint(
      name: "ck_evaluation_response_values",
      table: "evaluation_responses",
      sql: "bank IN ('CE','RV') AND revision >= 1 AND generation >= 1 AND length(trim(question_id)) > 0 AND length(trim(answer)) > 0 " +
           "AND ((answer_state = 'ANSWERED' AND answer NOT IN ('__UNANSWERED__','__NOT_APPLICABLE__') AND applicability_reason IS NULL) " +
           "OR (answer_state = 'UNANSWERED' AND answer = '__UNANSWERED__' AND evidence_reference IS NULL AND applicability_reason IS NULL) " +
           "OR (answer_state = 'NOT_APPLICABLE' AND answer = '__NOT_APPLICABLE__' AND applicability_reason IS NOT NULL AND length(trim(applicability_reason)) > 0))");

    migrationBuilder.CreateTable(
      name: "acceptance_scoring_rule_set_revisions",
      columns: table => new
      {
        id = table.Column<Guid>(type: "uuid", nullable: false),
        firm_id = table.Column<Guid>(type: "uuid", nullable: false),
        bank = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
        template_version = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
        revision = table.Column<int>(type: "integer", nullable: false),
        rules_json = table.Column<string>(type: "text", nullable: false),
        rules_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
        request_id = table.Column<Guid>(type: "uuid", nullable: false),
        created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
        created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
      },
      constraints: table =>
      {
        table.PrimaryKey("PK_acceptance_scoring_rule_set_revisions", x => x.id);
        table.UniqueConstraint("AK_acceptance_scoring_revisions_firm_id_id", x => new { x.firm_id, x.id });
        table.CheckConstraint("ck_acceptance_scoring_revision",
          "bank IN ('CE','RV') AND revision >= 1 AND length(trim(template_version)) > 0 AND " +
          "rules_sha256 ~ '^[0-9a-f]{64}$' AND request_id <> '00000000-0000-0000-0000-000000000000'::uuid AND " +
          "length(rules_json::text) BETWEEN 1 AND 200000");
        table.ForeignKey("fk_acceptance_scoring_revision_firm", x => x.firm_id,
          "firm_safety_states", "id", onDelete: ReferentialAction.Restrict);
        table.ForeignKey("fk_acceptance_scoring_revision_creator", x => new { x.firm_id, x.created_by_user_id },
          "users", new[] { "firm_id", "id" }, onDelete: ReferentialAction.Restrict);
      });

    migrationBuilder.CreateTable(
      name: "unlisted_service_route_requests",
      columns: table => new
      {
        id = table.Column<Guid>(type: "uuid", nullable: false),
        firm_id = table.Column<Guid>(type: "uuid", nullable: false),
        lead_id = table.Column<Guid>(type: "uuid", nullable: false),
        request_id = table.Column<Guid>(type: "uuid", nullable: false),
        request_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
        requested_service_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
        service_summary = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
        prospective_legal_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
        prospective_registration_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
        prospective_jurisdiction = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
        entity_scope = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: false),
        period_start = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
        period_end = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
        submitted_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
        submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
      },
      constraints: table =>
      {
        table.PrimaryKey("PK_unlisted_service_route_requests", x => x.id);
        table.UniqueConstraint("AK_unlisted_service_route_requests_firm_id_id", x => new { x.firm_id, x.id });
        table.CheckConstraint("ck_unlisted_service_route_request_values",
          "request_id <> '00000000-0000-0000-0000-000000000000'::uuid AND request_sha256 ~ '^[0-9a-f]{64}$' AND " +
          "length(trim(requested_service_name)) BETWEEN 1 AND 100 AND length(trim(service_summary)) BETWEEN 1 AND 4000 AND " +
          "length(trim(prospective_legal_name)) BETWEEN 1 AND 300 AND " +
          "(prospective_registration_number IS NULL OR length(trim(prospective_registration_number)) BETWEEN 1 AND 64) AND " +
          "(prospective_jurisdiction IS NULL OR length(trim(prospective_jurisdiction)) BETWEEN 1 AND 100) AND " +
          "length(trim(entity_scope)) BETWEEN 1 AND 10000 AND length(period_start) = 10 AND length(period_end) = 10 AND " +
          "period_start <= period_end");
        table.ForeignKey("fk_unlisted_service_route_request_lead", x => new { x.firm_id, x.lead_id },
          "leads", new[] { "firm_id", "id" }, onDelete: ReferentialAction.Restrict);
        table.ForeignKey("fk_unlisted_service_route_request_submitter", x => new { x.firm_id, x.submitted_by_user_id },
          "users", new[] { "firm_id", "id" }, onDelete: ReferentialAction.Restrict);
      });

    migrationBuilder.CreateTable(
      name: "acceptance_scoring_rule_set_decisions",
      columns: table => new
      {
        id = table.Column<Guid>(type: "uuid", nullable: false),
        firm_id = table.Column<Guid>(type: "uuid", nullable: false),
        revision_id = table.Column<Guid>(type: "uuid", nullable: false),
        decision = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
        request_id = table.Column<Guid>(type: "uuid", nullable: false),
        request_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
        rationale = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
        decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
        decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
      },
      constraints: table =>
      {
        table.PrimaryKey("PK_acceptance_scoring_rule_set_decisions", x => x.id);
        table.CheckConstraint("ck_acceptance_scoring_decision",
          "decision IN ('APPROVE','RETIRE') AND request_id <> '00000000-0000-0000-0000-000000000000'::uuid AND " +
          "request_sha256 ~ '^[0-9a-f]{64}$' AND length(trim(rationale)) > 0");
        table.ForeignKey("fk_acceptance_scoring_decision_revision", x => new { x.firm_id, x.revision_id },
          "acceptance_scoring_rule_set_revisions", new[] { "firm_id", "id" }, onDelete: ReferentialAction.Restrict);
        table.ForeignKey("fk_acceptance_scoring_decision_partner", x => new { x.firm_id, x.decided_by_user_id },
          "users", new[] { "firm_id", "id" }, onDelete: ReferentialAction.Restrict);
      });

    migrationBuilder.CreateTable(
      name: "unlisted_service_route_decisions",
      columns: table => new
      {
        id = table.Column<Guid>(type: "uuid", nullable: false),
        firm_id = table.Column<Guid>(type: "uuid", nullable: false),
        service_route_request_id = table.Column<Guid>(type: "uuid", nullable: false),
        request_id = table.Column<Guid>(type: "uuid", nullable: false),
        request_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
        decision = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
        rationale = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
        decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
        decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
      },
      constraints: table =>
      {
        table.PrimaryKey("PK_unlisted_service_route_decisions", x => x.id);
        table.UniqueConstraint("AK_unlisted_service_route_decisions_firm_id_id", x => new { x.firm_id, x.id });
        table.CheckConstraint("ck_unlisted_service_route_decision_values",
          "request_id <> '00000000-0000-0000-0000-000000000000'::uuid AND request_sha256 ~ '^[0-9a-f]{64}$' AND " +
          "decision IN ('APPROVE_FOR_PROFILE','REJECT') AND length(trim(rationale)) BETWEEN 1 AND 2000");
        table.ForeignKey("fk_unlisted_service_route_decision_request", x => new { x.firm_id, x.service_route_request_id },
          "unlisted_service_route_requests", new[] { "firm_id", "id" }, onDelete: ReferentialAction.Restrict);
        table.ForeignKey("fk_unlisted_service_route_decision_partner", x => new { x.firm_id, x.decided_by_user_id },
          "users", new[] { "firm_id", "id" }, onDelete: ReferentialAction.Restrict);
      });

    migrationBuilder.AddForeignKey(
      name: "fk_acceptance_decision_scoring_rule_revision",
      table: "acceptance_decisions",
      columns: new[] { "firm_id", "scoring_rule_set_revision_id" },
      principalTable: "acceptance_scoring_rule_set_revisions",
      principalColumns: new[] { "firm_id", "id" },
      onDelete: ReferentialAction.Restrict);

    migrationBuilder.CreateIndex(
      name: "ix_acceptance_decision_scoring_rule_revision",
      table: "acceptance_decisions",
      columns: new[] { "firm_id", "scoring_rule_set_revision_id" });

    migrationBuilder.CreateIndex(
      name: "ux_acceptance_scoring_revision",
      table: "acceptance_scoring_rule_set_revisions",
      columns: new[] { "firm_id", "bank", "template_version", "revision" },
      unique: true);

    migrationBuilder.CreateIndex(
      name: "ux_acceptance_scoring_revision_request",
      table: "acceptance_scoring_rule_set_revisions",
      columns: new[] { "firm_id", "request_id" },
      unique: true);

    migrationBuilder.CreateIndex(
      name: "ix_acceptance_scoring_revision_creator",
      table: "acceptance_scoring_rule_set_revisions",
      columns: new[] { "firm_id", "created_by_user_id" });

    migrationBuilder.CreateIndex(
      name: "ux_acceptance_scoring_decision_request",
      table: "acceptance_scoring_rule_set_decisions",
      columns: new[] { "firm_id", "request_id" },
      unique: true);

    migrationBuilder.CreateIndex(
      name: "ix_acceptance_scoring_decision_history",
      table: "acceptance_scoring_rule_set_decisions",
      columns: new[] { "firm_id", "revision_id", "decided_at", "id" });

    migrationBuilder.CreateIndex(
      name: "ix_acceptance_scoring_decision_partner",
      table: "acceptance_scoring_rule_set_decisions",
      columns: new[] { "firm_id", "decided_by_user_id" });

    migrationBuilder.CreateIndex(
      name: "ux_unlisted_service_route_request_idempotency",
      table: "unlisted_service_route_requests",
      columns: new[] { "firm_id", "request_id" },
      unique: true);

    migrationBuilder.CreateIndex(
      name: "ix_unlisted_service_route_request_lead",
      table: "unlisted_service_route_requests",
      columns: new[] { "firm_id", "lead_id", "submitted_at", "id" });

    migrationBuilder.CreateIndex(
      name: "ix_unlisted_service_route_request_submitter",
      table: "unlisted_service_route_requests",
      columns: new[] { "firm_id", "submitted_by_user_id" });

    migrationBuilder.CreateIndex(
      name: "ux_unlisted_service_route_decision_idempotency",
      table: "unlisted_service_route_decisions",
      columns: new[] { "firm_id", "request_id" },
      unique: true);

    migrationBuilder.CreateIndex(
      name: "ux_unlisted_service_route_decision_once",
      table: "unlisted_service_route_decisions",
      columns: new[] { "firm_id", "service_route_request_id" },
      unique: true);

    migrationBuilder.CreateIndex(
      name: "ix_unlisted_service_route_decision_partner",
      table: "unlisted_service_route_decisions",
      columns: new[] { "firm_id", "decided_by_user_id" });

    // Questionnaire revisions and scoring/service dispositions retain audit evidence for later review.
    migrationBuilder.Sql(
      """
      CREATE FUNCTION guard_acceptance_discovery_evidence_mutation() RETURNS trigger LANGUAGE plpgsql AS $$
      BEGIN
        RAISE EXCEPTION 'Acceptance and discovery review evidence is append-only.' USING ERRCODE = '55000';
      END;
      $$;

      CREATE TRIGGER trg_evaluation_responses_append_only
        BEFORE UPDATE OR DELETE ON evaluation_responses
        FOR EACH ROW EXECUTE FUNCTION guard_acceptance_discovery_evidence_mutation();
      CREATE TRIGGER trg_acceptance_scoring_revisions_append_only
        BEFORE UPDATE OR DELETE ON acceptance_scoring_rule_set_revisions
        FOR EACH ROW EXECUTE FUNCTION guard_acceptance_discovery_evidence_mutation();
      CREATE TRIGGER trg_acceptance_scoring_decisions_append_only
        BEFORE UPDATE OR DELETE ON acceptance_scoring_rule_set_decisions
        FOR EACH ROW EXECUTE FUNCTION guard_acceptance_discovery_evidence_mutation();
      CREATE TRIGGER trg_unlisted_service_route_requests_append_only
        BEFORE UPDATE OR DELETE ON unlisted_service_route_requests
        FOR EACH ROW EXECUTE FUNCTION guard_acceptance_discovery_evidence_mutation();
      CREATE TRIGGER trg_unlisted_service_route_decisions_append_only
        BEFORE UPDATE OR DELETE ON unlisted_service_route_decisions
        FOR EACH ROW EXECUTE FUNCTION guard_acceptance_discovery_evidence_mutation();

      CREATE TRIGGER trg_evaluation_responses_no_truncate
        BEFORE TRUNCATE ON evaluation_responses
        FOR EACH STATEMENT EXECUTE FUNCTION guard_acceptance_discovery_evidence_mutation();
      CREATE TRIGGER trg_acceptance_scoring_revisions_no_truncate
        BEFORE TRUNCATE ON acceptance_scoring_rule_set_revisions
        FOR EACH STATEMENT EXECUTE FUNCTION guard_acceptance_discovery_evidence_mutation();
      CREATE TRIGGER trg_acceptance_scoring_decisions_no_truncate
        BEFORE TRUNCATE ON acceptance_scoring_rule_set_decisions
        FOR EACH STATEMENT EXECUTE FUNCTION guard_acceptance_discovery_evidence_mutation();
      CREATE TRIGGER trg_unlisted_service_route_requests_no_truncate
        BEFORE TRUNCATE ON unlisted_service_route_requests
        FOR EACH STATEMENT EXECUTE FUNCTION guard_acceptance_discovery_evidence_mutation();
      CREATE TRIGGER trg_unlisted_service_route_decisions_no_truncate
        BEFORE TRUNCATE ON unlisted_service_route_decisions
        FOR EACH STATEMENT EXECUTE FUNCTION guard_acceptance_discovery_evidence_mutation();
      """);
  }

  protected override void Down(MigrationBuilder migrationBuilder)
  {
    migrationBuilder.Sql(
      """
      LOCK TABLE acceptance_scoring_rule_set_revisions, acceptance_scoring_rule_set_decisions,
        unlisted_service_route_requests, unlisted_service_route_decisions,
        evaluation_responses, acceptance_decisions IN ACCESS EXCLUSIVE MODE;
      DO $$
      BEGIN
        IF EXISTS (SELECT 1 FROM acceptance_scoring_rule_set_revisions)
          OR EXISTS (SELECT 1 FROM acceptance_scoring_rule_set_decisions)
          OR EXISTS (SELECT 1 FROM unlisted_service_route_requests)
          OR EXISTS (SELECT 1 FROM unlisted_service_route_decisions)
          OR EXISTS (SELECT 1 FROM acceptance_decisions WHERE scoring_rule_set_revision_id IS NOT NULL)
          OR EXISTS (SELECT 1 FROM evaluation_responses
            WHERE answer_state <> 'ANSWERED' OR applicability_reason IS NOT NULL) THEN
          RAISE EXCEPTION 'Discovery and acceptance evaluation evidence is retained; rollback is refused.'
            USING ERRCODE = '55000';
        END IF;
      END;
      $$;

      DROP TRIGGER IF EXISTS trg_evaluation_responses_no_truncate ON evaluation_responses;
      DROP TRIGGER IF EXISTS trg_acceptance_scoring_revisions_no_truncate ON acceptance_scoring_rule_set_revisions;
      DROP TRIGGER IF EXISTS trg_acceptance_scoring_decisions_no_truncate ON acceptance_scoring_rule_set_decisions;
      DROP TRIGGER IF EXISTS trg_unlisted_service_route_requests_no_truncate ON unlisted_service_route_requests;
      DROP TRIGGER IF EXISTS trg_unlisted_service_route_decisions_no_truncate ON unlisted_service_route_decisions;
      DROP TRIGGER IF EXISTS trg_evaluation_responses_append_only ON evaluation_responses;
      DROP TRIGGER IF EXISTS trg_acceptance_scoring_revisions_append_only ON acceptance_scoring_rule_set_revisions;
      DROP TRIGGER IF EXISTS trg_acceptance_scoring_decisions_append_only ON acceptance_scoring_rule_set_decisions;
      DROP TRIGGER IF EXISTS trg_unlisted_service_route_requests_append_only ON unlisted_service_route_requests;
      DROP TRIGGER IF EXISTS trg_unlisted_service_route_decisions_append_only ON unlisted_service_route_decisions;
      DROP FUNCTION IF EXISTS guard_acceptance_discovery_evidence_mutation();
      """);

    migrationBuilder.DropIndex(
      name: "ix_acceptance_decision_scoring_rule_revision",
      table: "acceptance_decisions");
    migrationBuilder.DropForeignKey(
      name: "fk_acceptance_decision_scoring_rule_revision",
      table: "acceptance_decisions");
    migrationBuilder.DropColumn(name: "scoring_rule_set_revision_id", table: "acceptance_decisions");

    migrationBuilder.DropTable(name: "unlisted_service_route_decisions");
    migrationBuilder.DropTable(name: "acceptance_scoring_rule_set_decisions");
    migrationBuilder.DropTable(name: "unlisted_service_route_requests");
    migrationBuilder.DropTable(name: "acceptance_scoring_rule_set_revisions");

    migrationBuilder.DropCheckConstraint(
      name: "ck_evaluation_response_values",
      table: "evaluation_responses");
    migrationBuilder.AddCheckConstraint(
      name: "ck_evaluation_response_values",
      table: "evaluation_responses",
      sql: "bank IN ('CE','RV') AND revision >= 1 AND generation >= 1 AND length(trim(question_id)) > 0 AND length(trim(answer)) > 0");
    migrationBuilder.DropColumn(name: "applicability_reason", table: "evaluation_responses");
    migrationBuilder.DropColumn(name: "answer_state", table: "evaluation_responses");
  }
}
