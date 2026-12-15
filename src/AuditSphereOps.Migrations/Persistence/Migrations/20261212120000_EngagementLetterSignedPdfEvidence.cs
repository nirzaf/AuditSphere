using System;
using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuditSphereOps.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AuditSphereDbContext))]
[Migration("20261212120000_EngagementLetterSignedPdfEvidence")]
public partial class EngagementLetterSignedPdfEvidence : Migration
{
  protected override void Up(MigrationBuilder migrationBuilder)
  {
    migrationBuilder.AddUniqueConstraint(
      name: "ak_engagement_letter_acceptance_scope",
      table: "engagement_letter_acceptance_evidence",
      columns: new[] { "firm_id", "practice_client_id", "id" });

    migrationBuilder.CreateTable(
      name: "engagement_letter_signed_pdf_evidence",
      columns: table => new
      {
        id = table.Column<Guid>(type: "uuid", nullable: false),
        firm_id = table.Column<Guid>(type: "uuid", nullable: false),
        practice_client_id = table.Column<Guid>(type: "uuid", nullable: false),
        acceptance_evidence_id = table.Column<Guid>(type: "uuid", nullable: false),
        file_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
        content = table.Column<byte[]>(type: "bytea", nullable: false),
        content_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
        uploaded_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
        uploaded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
      },
      constraints: table =>
      {
        table.PrimaryKey("PK_engagement_letter_signed_pdf_evidence", x => x.id);
        table.UniqueConstraint("ak_engagement_letter_signed_pdf_acceptance_scope", x =>
          new { x.firm_id, x.practice_client_id, x.acceptance_evidence_id, x.id });
        table.CheckConstraint("ck_engagement_letter_signed_pdf_evidence_values",
          "length(trim(file_name)) > 0 AND right(lower(file_name), 4) = '.pdf' AND octet_length(content) BETWEEN 1 AND 10485760 AND content_sha256 ~ '^[a-f0-9]{64}$'");
        table.ForeignKey("fk_engagement_letter_signed_pdf_acceptance_scope", x =>
            new { x.firm_id, x.practice_client_id, x.acceptance_evidence_id },
          "engagement_letter_acceptance_evidence", new[] { "firm_id", "practice_client_id", "id" },
          onDelete: ReferentialAction.Restrict);
        table.ForeignKey("fk_engagement_letter_signed_pdf_uploader_scope", x => new { x.firm_id, x.uploaded_by_user_id },
          "users", new[] { "firm_id", "id" }, onDelete: ReferentialAction.Restrict);
      });

    migrationBuilder.CreateTable(
      name: "engagement_letter_signed_pdf_verifications",
      columns: table => new
      {
        id = table.Column<Guid>(type: "uuid", nullable: false),
        firm_id = table.Column<Guid>(type: "uuid", nullable: false),
        practice_client_id = table.Column<Guid>(type: "uuid", nullable: false),
        acceptance_evidence_id = table.Column<Guid>(type: "uuid", nullable: false),
        signed_pdf_evidence_id = table.Column<Guid>(type: "uuid", nullable: false),
        letter_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
        signed_pdf_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
        verified_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
        verified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
        reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
        request_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
      },
      constraints: table =>
      {
        table.PrimaryKey("PK_engagement_letter_signed_pdf_verifications", x => x.id);
        table.CheckConstraint("ck_engagement_letter_signed_pdf_verification_values",
          "letter_sha256 ~ '^[a-f0-9]{64}$' AND signed_pdf_sha256 ~ '^[a-f0-9]{64}$' AND length(trim(reason)) BETWEEN 10 AND 2000 AND request_hash ~ '^[a-f0-9]{64}$'");
        table.ForeignKey("fk_engagement_letter_signed_pdf_verification_evidence_scope", x =>
            new { x.firm_id, x.practice_client_id, x.acceptance_evidence_id, x.signed_pdf_evidence_id },
          "engagement_letter_signed_pdf_evidence", new[] { "firm_id", "practice_client_id", "acceptance_evidence_id", "id" },
          onDelete: ReferentialAction.Restrict);
        table.ForeignKey("fk_engagement_letter_signed_pdf_verification_user_scope", x => new { x.firm_id, x.verified_by_user_id },
          "users", new[] { "firm_id", "id" }, onDelete: ReferentialAction.Restrict);
      });

    migrationBuilder.CreateIndex(
      name: "ix_el_signed_pdf_acceptance_hash",
      table: "engagement_letter_signed_pdf_evidence",
      columns: new[] { "firm_id", "acceptance_evidence_id", "content_sha256" },
      unique: true);

    migrationBuilder.CreateIndex(
      name: "ix_el_signed_pdf_acceptance_scope",
      table: "engagement_letter_signed_pdf_evidence",
      columns: new[] { "firm_id", "practice_client_id", "acceptance_evidence_id" });

    migrationBuilder.CreateIndex(
      name: "ix_el_signed_pdf_uploader_scope",
      table: "engagement_letter_signed_pdf_evidence",
      columns: new[] { "firm_id", "uploaded_by_user_id" });

    migrationBuilder.CreateIndex(
      name: "ix_el_signed_pdf_verification_acceptance",
      table: "engagement_letter_signed_pdf_verifications",
      columns: new[] { "firm_id", "acceptance_evidence_id" },
      unique: true);

    migrationBuilder.CreateIndex(
      name: "ix_el_signed_pdf_verification_request",
      table: "engagement_letter_signed_pdf_verifications",
      columns: new[] { "firm_id", "verified_by_user_id", "request_hash" },
      unique: true);

    migrationBuilder.CreateIndex(
      name: "ix_el_signed_pdf_verification_evidence_scope",
      table: "engagement_letter_signed_pdf_verifications",
      columns: new[] { "firm_id", "practice_client_id", "acceptance_evidence_id", "signed_pdf_evidence_id" });

    migrationBuilder.CreateIndex(
      name: "ix_el_signed_pdf_verification_user_scope",
      table: "engagement_letter_signed_pdf_verifications",
      columns: new[] { "firm_id", "verified_by_user_id" });

    migrationBuilder.Sql(
      """
      CREATE OR REPLACE FUNCTION guard_engagement_letter_signed_pdf_mutation()
      RETURNS trigger LANGUAGE plpgsql AS $$
      BEGIN
        RAISE EXCEPTION 'Engagement letter signed-PDF evidence and verification are append-only.' USING ERRCODE = '55000';
      END;
      $$;

      CREATE OR REPLACE FUNCTION reject_engagement_letter_signed_pdf_truncate()
      RETURNS trigger LANGUAGE plpgsql AS $$
      BEGIN
        RAISE EXCEPTION 'Engagement letter signed-PDF evidence and verification cannot be truncated.' USING ERRCODE = '55000';
      END;
      $$;

      CREATE TRIGGER trg_engagement_letter_signed_pdf_evidence_append_only
        BEFORE UPDATE OR DELETE ON engagement_letter_signed_pdf_evidence
        FOR EACH ROW EXECUTE FUNCTION guard_engagement_letter_signed_pdf_mutation();
      CREATE TRIGGER trg_engagement_letter_signed_pdf_verifications_append_only
        BEFORE UPDATE OR DELETE ON engagement_letter_signed_pdf_verifications
        FOR EACH ROW EXECUTE FUNCTION guard_engagement_letter_signed_pdf_mutation();
      CREATE TRIGGER trg_engagement_letter_signed_pdf_evidence_no_truncate
        BEFORE TRUNCATE ON engagement_letter_signed_pdf_evidence
        FOR EACH STATEMENT EXECUTE FUNCTION reject_engagement_letter_signed_pdf_truncate();
      CREATE TRIGGER trg_engagement_letter_signed_pdf_verifications_no_truncate
        BEFORE TRUNCATE ON engagement_letter_signed_pdf_verifications
        FOR EACH STATEMENT EXECUTE FUNCTION reject_engagement_letter_signed_pdf_truncate();
      """);
  }

  protected override void Down(MigrationBuilder migrationBuilder)
  {
    migrationBuilder.Sql(
      """
      LOCK TABLE engagement_letter_signed_pdf_evidence, engagement_letter_signed_pdf_verifications
        IN ACCESS EXCLUSIVE MODE;
      DO $$
      BEGIN
        IF EXISTS (SELECT 1 FROM engagement_letter_signed_pdf_evidence)
          OR EXISTS (SELECT 1 FROM engagement_letter_signed_pdf_verifications) THEN
          RAISE EXCEPTION 'Signed engagement letter PDF evidence is retained; rollback is refused.';
        END IF;
      END;
      $$;
      DROP TRIGGER IF EXISTS trg_engagement_letter_signed_pdf_evidence_no_truncate ON engagement_letter_signed_pdf_evidence;
      DROP TRIGGER IF EXISTS trg_engagement_letter_signed_pdf_verifications_no_truncate ON engagement_letter_signed_pdf_verifications;
      DROP TRIGGER IF EXISTS trg_engagement_letter_signed_pdf_evidence_append_only ON engagement_letter_signed_pdf_evidence;
      DROP TRIGGER IF EXISTS trg_engagement_letter_signed_pdf_verifications_append_only ON engagement_letter_signed_pdf_verifications;
      DROP FUNCTION IF EXISTS reject_engagement_letter_signed_pdf_truncate();
      DROP FUNCTION IF EXISTS guard_engagement_letter_signed_pdf_mutation();
      """);
    migrationBuilder.DropTable(name: "engagement_letter_signed_pdf_verifications");
    migrationBuilder.DropTable(name: "engagement_letter_signed_pdf_evidence");
    migrationBuilder.DropUniqueConstraint(
      name: "ak_engagement_letter_acceptance_scope",
      table: "engagement_letter_acceptance_evidence");
  }
}
