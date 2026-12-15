using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuditSphereOps.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AuditSphereDbContext))]
[Migration("20261214193000_AcceptanceQuestionSourcePoliciesAndEvidence")]
public partial class AcceptanceQuestionSourcePoliciesAndEvidence : Migration
{
  protected override void Up(MigrationBuilder migrationBuilder)
  {
    migrationBuilder.AddColumn<string>(
      name: "question_requirement", table: "question_definitions", type: "character varying(24)",
      maxLength: 24, nullable: false, defaultValue: "REQUIRED");
    migrationBuilder.AddColumn<string>(
      name: "attachment_requirement", table: "question_definitions", type: "character varying(16)",
      maxLength: 16, nullable: false, defaultValue: "OPTIONAL");
    migrationBuilder.AddColumn<string>(
      name: "answer_risk_treatment", table: "question_definitions", type: "character varying(48)",
      maxLength: 48, nullable: false, defaultValue: "PARTNER_REVIEW_IF_UNFAVORABLE_AMBER");

    migrationBuilder.CreateTable(
      name: "acceptance_question_evidence_actions",
      columns: table => new
      {
        id = table.Column<Guid>(type: "uuid", nullable: false),
        firm_id = table.Column<Guid>(type: "uuid", nullable: false),
        practice_client_id = table.Column<Guid>(type: "uuid", nullable: false),
        bank = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
        question_id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
        generation = table.Column<long>(type: "bigint", nullable: false),
        revision = table.Column<long>(type: "bigint", nullable: false),
        action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
        skip_reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
        file_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
        content_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
        content = table.Column<byte[]>(type: "bytea", nullable: true),
        byte_count = table.Column<long>(type: "bigint", nullable: true),
        content_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
        actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
        created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
        request_id = table.Column<Guid>(type: "uuid", nullable: false),
        request_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
      },
      constraints: table =>
      {
        table.PrimaryKey("PK_acceptance_question_evidence_actions", x => x.id);
        table.UniqueConstraint("AK_acceptance_question_evidence_actions_firm_id_id", x => new { x.firm_id, x.id });
        table.CheckConstraint("ck_acceptance_question_evidence_scope",
          "bank IN ('CE','RV') AND question_id ~ '^(CE|RV)-[0-9]{3}$' AND " +
          "((bank = 'CE' AND question_id LIKE 'CE-%') OR (bank = 'RV' AND question_id LIKE 'RV-%')) AND " +
          "generation >= 1 AND revision >= 1 AND request_id <> '00000000-0000-0000-0000-000000000000'::uuid AND " +
          "request_sha256 ~ '^[a-f0-9]{64}$'");
        table.CheckConstraint("ck_acceptance_question_evidence_action",
          "(action = 'ATTACHED' AND skip_reason IS NULL AND file_name IS NOT NULL AND length(trim(file_name)) BETWEEN 5 AND 255 " +
          "AND right(lower(file_name), 4) = '.pdf' AND content_type = 'application/pdf' AND content IS NOT NULL " +
          "AND byte_count BETWEEN 1 AND 10485760 AND byte_count = octet_length(content) " +
          "AND content_sha256 ~ '^[a-f0-9]{64}$') OR " +
          "(action = 'SKIPPED' AND skip_reason IS NOT NULL AND length(trim(skip_reason)) BETWEEN 3 AND 2000 " +
          "AND file_name IS NULL AND content_type IS NULL AND content IS NULL AND byte_count IS NULL AND content_sha256 IS NULL)");
        table.ForeignKey("fk_acceptance_question_evidence_client", x => new { x.firm_id, x.practice_client_id },
          "practice_clients", new[] { "firm_id", "id" }, onDelete: ReferentialAction.Restrict);
        table.ForeignKey("fk_acceptance_question_evidence_actor", x => new { x.firm_id, x.actor_user_id },
          "users", new[] { "firm_id", "id" }, onDelete: ReferentialAction.Restrict);
      });

    migrationBuilder.CreateIndex(
      name: "ux_acceptance_question_evidence_revision",
      table: "acceptance_question_evidence_actions",
      columns: new[] { "firm_id", "practice_client_id", "bank", "question_id", "generation", "revision" }, unique: true);
    migrationBuilder.CreateIndex(
      name: "ux_acceptance_question_evidence_request",
      table: "acceptance_question_evidence_actions",
      columns: new[] { "firm_id", "actor_user_id", "request_id" }, unique: true);

    migrationBuilder.Sql(
      """
      DO $$
      BEGIN
        IF EXISTS (SELECT 1 FROM questionnaire_templates WHERE id = '00000000-0000-0000-0000-0000000000ce' AND version NOT IN ('1.0','1.1')) OR
           EXISTS (SELECT 1 FROM questionnaire_templates WHERE id = '00000000-0000-0000-0000-0000000000ba' AND version NOT IN ('1.1','1.2')) THEN
          RAISE EXCEPTION 'Acceptance questionnaire version changed outside the reviewed source migration.' USING ERRCODE = '55000';
        END IF;
        IF EXISTS (SELECT 1 FROM questionnaire_templates WHERE id = '00000000-0000-0000-0000-0000000000ce') AND
           (SELECT count(*) FROM question_definitions WHERE template_id = '00000000-0000-0000-0000-0000000000ce') <> 62 THEN
          RAISE EXCEPTION 'The current CE question bank is incomplete; acceptance policy migration refused.' USING ERRCODE = '55000';
        END IF;
        IF EXISTS (SELECT 1 FROM questionnaire_templates WHERE id = '00000000-0000-0000-0000-0000000000ba') AND
           (SELECT count(*) FROM question_definitions WHERE template_id = '00000000-0000-0000-0000-0000000000ba') <> 32 THEN
          RAISE EXCEPTION 'The current RV question bank is incomplete; acceptance policy migration refused.' USING ERRCODE = '55000';
        END IF;
      END $$;

      UPDATE questionnaire_templates
      SET version = CASE id
          WHEN '00000000-0000-0000-0000-0000000000ce'::uuid THEN '1.1'
          WHEN '00000000-0000-0000-0000-0000000000ba'::uuid THEN '1.2'
          ELSE version END,
          name = CASE id
          WHEN '00000000-0000-0000-0000-0000000000ce'::uuid THEN 'Client Acquisition & Evaluation Bank (CE-62)'
          WHEN '00000000-0000-0000-0000-0000000000ba'::uuid THEN 'Continuance & Review Question Bank (RV-32)'
          ELSE name END
      WHERE id IN ('00000000-0000-0000-0000-0000000000ce','00000000-0000-0000-0000-0000000000ba');

      UPDATE question_definitions q
      SET question_requirement = CASE WHEN q.question_code = 'RV-016' THEN 'PENDING_DECISION' ELSE 'REQUIRED' END,
          attachment_requirement = CASE
            WHEN q.question_code IN ('CE-001','CE-002','CE-003','CE-004','CE-010','CE-011','CE-012','CE-023','CE-030','CE-037','CE-040','CE-050','CE-060','CE-062','CE-070','CE-071','CE-073','CE-075','CE-076','CE-084','CE-091','RV-023','RV-024','RV-026') THEN 'REQUIRED'
            WHEN q.question_code IN ('CE-044','CE-093','CE-096','RV-030') THEN 'NONE'
            ELSE 'OPTIONAL'
          END,
          answer_risk_treatment = CASE
            WHEN q.question_code IN ('CE-001','CE-004','CE-011','CE-023','CE-030','CE-060','CE-062','CE-070','CE-071','CE-073','CE-075','CE-076','CE-084','CE-091','RV-023','RV-024') THEN 'MANDATORY_FAVORABLE_RED'
            WHEN q.question_code IN ('CE-093','CE-096','RV-011','RV-028','RV-030') THEN 'OPTIONAL_NO_IMPACT'
            ELSE 'PARTNER_REVIEW_IF_UNFAVORABLE_AMBER'
          END,
          requires_evidence = q.question_code IN ('CE-001','CE-002','CE-003','CE-004','CE-010','CE-011','CE-012','CE-023','CE-030','CE-037','CE-040','CE-050','CE-060','CE-062','CE-070','CE-071','CE-073','CE-075','CE-076','CE-084','CE-091','RV-023','RV-024','RV-026')
      WHERE q.template_id IN ('00000000-0000-0000-0000-0000000000ce','00000000-0000-0000-0000-0000000000ba');

      CREATE TRIGGER trg_acceptance_question_evidence_actions_append_only
        BEFORE UPDATE OR DELETE ON acceptance_question_evidence_actions
        FOR EACH ROW EXECUTE FUNCTION guard_acceptance_discovery_evidence_mutation();
      CREATE TRIGGER trg_acceptance_question_evidence_actions_no_truncate
        BEFORE TRUNCATE ON acceptance_question_evidence_actions
        FOR EACH STATEMENT EXECUTE FUNCTION guard_acceptance_discovery_evidence_mutation();
      """);

    migrationBuilder.AddCheckConstraint(
      name: "ck_question_acceptance_policy", table: "question_definitions",
      sql: "question_requirement IN ('REQUIRED','PENDING_DECISION') " +
           "AND attachment_requirement IN ('REQUIRED','OPTIONAL','NONE') " +
           "AND answer_risk_treatment IN ('MANDATORY_FAVORABLE_RED','PARTNER_REVIEW_IF_UNFAVORABLE_AMBER','OPTIONAL_NO_IMPACT') " +
           "AND requires_evidence = (attachment_requirement = 'REQUIRED')");
  }

  protected override void Down(MigrationBuilder migrationBuilder)
  {
    migrationBuilder.Sql(
      """
      DO $$
      BEGIN
        IF EXISTS (SELECT 1 FROM acceptance_question_evidence_actions) OR
           EXISTS (SELECT 1 FROM acceptance_scoring_rule_set_revisions WHERE (bank = 'CE' AND template_version = '1.1') OR (bank = 'RV' AND template_version = '1.2')) OR
           EXISTS (SELECT 1 FROM acceptance_decisions WHERE evaluation_template_version LIKE '%CE:1.1%' OR evaluation_template_version LIKE '%RV:1.2%') THEN
          RAISE EXCEPTION 'Reviewed acceptance questionnaire evidence refers to this policy revision; downgrade refused.' USING ERRCODE = '55000';
        END IF;
      END $$;

      -- Preserve the refusal as the first Down operation. Once it passes, remove the
      -- cross-column invariant before restoring the legacy requires_evidence values.
      ALTER TABLE question_definitions DROP CONSTRAINT ck_question_acceptance_policy;

      DROP TRIGGER IF EXISTS trg_acceptance_question_evidence_actions_no_truncate ON acceptance_question_evidence_actions;
      DROP TRIGGER IF EXISTS trg_acceptance_question_evidence_actions_append_only ON acceptance_question_evidence_actions;

      UPDATE question_definitions
      SET requires_evidence = question_code IN ('CE-001','CE-002','CE-003','CE-004','CE-010','CE-011','CE-012','CE-023','CE-030','CE-031','CE-032','CE-035','CE-037','CE-040','CE-041','CE-043','CE-050','CE-070','CE-071','CE-075','CE-076','CE-084','CE-097','RV-001','RV-002','RV-009','RV-015','RV-017','RV-020','RV-023','RV-026','RV-030','RV-031','RV-032')
      WHERE template_id IN ('00000000-0000-0000-0000-0000000000ce','00000000-0000-0000-0000-0000000000ba');

      UPDATE questionnaire_templates
      SET version = CASE id
          WHEN '00000000-0000-0000-0000-0000000000ce'::uuid THEN '1.0'
          WHEN '00000000-0000-0000-0000-0000000000ba'::uuid THEN '1.1'
          ELSE version END,
          name = CASE id
          WHEN '00000000-0000-0000-0000-0000000000ce'::uuid THEN 'Client Acquisition & Evaluation Bank (CE-62)'
          WHEN '00000000-0000-0000-0000-0000000000ba'::uuid THEN 'Continuance & Review Question Bank (RV-30)'
          ELSE name END
      WHERE id IN ('00000000-0000-0000-0000-0000000000ce','00000000-0000-0000-0000-0000000000ba');
      """);

    migrationBuilder.DropTable(name: "acceptance_question_evidence_actions");
    migrationBuilder.DropColumn(name: "question_requirement", table: "question_definitions");
    migrationBuilder.DropColumn(name: "attachment_requirement", table: "question_definitions");
    migrationBuilder.DropColumn(name: "answer_risk_treatment", table: "question_definitions");
  }
}
