using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuditSphereOps.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AuditSphereDbContext))]
[Migration("20261216102200_AcceptanceQuestionEvidenceFormats")]
public partial class AcceptanceQuestionEvidenceFormats : Migration
{
  protected override void Up(MigrationBuilder migrationBuilder) =>
    ReplaceConstraint(migrationBuilder, "content_type IS NOT NULL AND ((right(lower(file_name), 4) = '.pdf' AND content_type = 'application/pdf') OR (right(lower(file_name), 5) = '.docx' AND content_type = 'application/vnd.openxmlformats-officedocument.wordprocessingml.document') OR (right(lower(file_name), 4) = '.png' AND content_type = 'image/png') OR ((right(lower(file_name), 4) = '.jpg' OR right(lower(file_name), 5) = '.jpeg') AND content_type = 'image/jpeg'))");

  // Re-adding the old validated constraint refuses rollback if any retained
  // non-PDF evidence exists; EF rolls back the migration transaction.
  protected override void Down(MigrationBuilder migrationBuilder) =>
    ReplaceConstraint(migrationBuilder, "right(lower(file_name), 4) = '.pdf' AND content_type = 'application/pdf'");

  private static void ReplaceConstraint(MigrationBuilder migrationBuilder, string formatPredicate)
  {
    const string table = "acceptance_question_evidence_actions";
    const string check = "ck_acceptance_question_evidence_action";
    migrationBuilder.DropCheckConstraint(check, table);
    migrationBuilder.AddCheckConstraint(check, table,
      "(action = 'ATTACHED' AND skip_reason IS NULL AND file_name IS NOT NULL AND length(trim(file_name)) BETWEEN 5 AND 255 " +
      "AND " + formatPredicate + " AND content IS NOT NULL " +
      "AND byte_count BETWEEN 1 AND 10485760 AND byte_count = octet_length(content) " +
      "AND content_sha256 ~ '^[a-f0-9]{64}$') OR " +
      "(action = 'SKIPPED' AND skip_reason IS NOT NULL AND length(trim(skip_reason)) BETWEEN 3 AND 2000 " +
      "AND file_name IS NULL AND content_type IS NULL " +
      "AND content IS NULL AND byte_count IS NULL AND content_sha256 IS NULL)");
  }
}
