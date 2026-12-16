using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace AuditSphereOps.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AuditSphereDbContext))]
[Migration("20261216120000_OptionalQuestionEvidenceFormats")]
public partial class OptionalQuestionEvidenceFormats : Migration
{
  protected override void Up(MigrationBuilder migrationBuilder)
  {
    migrationBuilder.DropCheckConstraint("ck_acceptance_question_evidence_action", "acceptance_question_evidence_actions");
    migrationBuilder.AddCheckConstraint("ck_acceptance_question_evidence_action", "acceptance_question_evidence_actions",
      """
      (action = 'ATTACHED' AND skip_reason IS NULL AND file_name IS NOT NULL AND length(trim(file_name)) BETWEEN 5 AND 255 AND content_type IS NOT NULL AND ((right(lower(file_name), 4) = '.pdf' AND content_type = 'application/pdf') OR (right(lower(file_name), 4) = '.doc' AND content_type = 'application/msword') OR (right(lower(file_name), 5) = '.docx' AND content_type = 'application/vnd.openxmlformats-officedocument.wordprocessingml.document') OR (right(lower(file_name), 4) IN ('.jpg','.png') AND content_type = CASE WHEN right(lower(file_name), 4) = '.png' THEN 'image/png' ELSE 'image/jpeg' END) OR (right(lower(file_name), 5) = '.jpeg' AND content_type = 'image/jpeg')) AND content IS NOT NULL AND byte_count IS NOT NULL AND content_sha256 IS NOT NULL AND byte_count BETWEEN 1 AND 10485760 AND byte_count = octet_length(content) AND content_sha256 ~ '^[a-f0-9]{64}$') OR (action = 'SKIPPED' AND skip_reason IS NOT NULL AND length(trim(skip_reason)) BETWEEN 3 AND 2000 AND file_name IS NULL AND content_type IS NULL AND content IS NULL AND byte_count IS NULL AND content_sha256 IS NULL)
      """);
  }

  protected override void Down(MigrationBuilder migrationBuilder)
  {
    migrationBuilder.Sql("""
      DO $$ BEGIN
        IF EXISTS (SELECT 1 FROM acceptance_question_evidence_actions
          WHERE action = 'ATTACHED' AND content_type <> 'application/pdf') THEN
          RAISE EXCEPTION 'Non-PDF question evidence exists; downgrade refused.' USING ERRCODE = '55000';
        END IF;
      END $$;
      """);
    migrationBuilder.DropCheckConstraint("ck_acceptance_question_evidence_action", "acceptance_question_evidence_actions");
    migrationBuilder.AddCheckConstraint("ck_acceptance_question_evidence_action", "acceptance_question_evidence_actions",
      """
      (action = 'ATTACHED' AND skip_reason IS NULL AND file_name IS NOT NULL AND length(trim(file_name)) BETWEEN 5 AND 255 AND right(lower(file_name), 4) = '.pdf' AND content_type = 'application/pdf' AND content IS NOT NULL AND byte_count BETWEEN 1 AND 10485760 AND byte_count = octet_length(content) AND content_sha256 ~ '^[a-f0-9]{64}$') OR (action = 'SKIPPED' AND skip_reason IS NOT NULL AND length(trim(skip_reason)) BETWEEN 3 AND 2000 AND file_name IS NULL AND content_type IS NULL AND content IS NULL AND byte_count IS NULL AND content_sha256 IS NULL)
      """);
  }
}
