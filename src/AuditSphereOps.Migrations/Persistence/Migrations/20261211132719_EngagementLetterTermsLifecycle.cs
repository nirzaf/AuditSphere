using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuditSphereOps.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EngagementLetterTermsLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_correspondence_dispatch_content",
                table: "correspondence_dispatch_records");

            migrationBuilder.AddColumn<string>(
                name: "recipient_authority_basis",
                table: "correspondence_dispatch_records",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "recipient_routing_id",
                table: "correspondence_dispatch_records",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "dispatch_channel",
                table: "correspondence_dispatch_records",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "dispatch_evidence_reference",
                table: "correspondence_dispatch_records",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "ak_correspondence_dispatch_recipient_scope",
                table: "correspondence_dispatch_records",
                columns: new[] { "firm_id", "practice_client_id", "id", "recipient_contact_id" });

            migrationBuilder.AddUniqueConstraint(
                name: "ak_correspondence_dispatch_records_firm_id_id",
                table: "correspondence_dispatch_records",
                columns: new[] { "firm_id", "id" });

            migrationBuilder.AddUniqueConstraint(
                name: "ak_commercial_documents_firm_id_id",
                table: "commercial_documents",
                columns: new[] { "firm_id", "id" });

            migrationBuilder.AddUniqueConstraint(
                name: "ak_client_contact_routings_contact_scope",
                table: "client_contact_routings",
                columns: new[] { "firm_id", "practice_client_id", "id", "client_contact_id" });

            migrationBuilder.CreateTable(
                name: "engagement_letter_acceptance_evidence",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    firm_id = table.Column<Guid>(type: "uuid", nullable: false),
                    practice_client_id = table.Column<Guid>(type: "uuid", nullable: false),
                    commercial_document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    correspondence_dispatch_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    respondent_contact_id = table.Column<Guid>(type: "uuid", nullable: false),
                    letter_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    respondent_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    respondent_email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    respondent_authority_basis = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    evidence_reference = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    channel = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    accepted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    recorded_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    request_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_engagement_letter_acceptance_evidence", x => x.id);
                    table.CheckConstraint("ck_engagement_letter_acceptance_evidence_values", "letter_sha256 ~ '^[a-f0-9]{64}$' AND length(trim(respondent_name)) > 0 AND length(trim(respondent_email)) > 0 AND length(trim(respondent_authority_basis)) > 0 AND length(trim(evidence_reference)) > 0 AND channel IN ('EMAIL','SIGNED_LETTER','IN_PERSON','PHONE') AND request_hash ~ '^[a-f0-9]{64}$'");
                    table.ForeignKey(
                        name: "FK_engagement_letter_acceptance_evidence_commercial_documents_~",
                        columns: x => new { x.firm_id, x.commercial_document_id },
                        principalTable: "commercial_documents",
                        principalColumns: new[] { "firm_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_engagement_letter_acceptance_evidence_correspondence_dispat~",
                        columns: x => new { x.firm_id, x.practice_client_id, x.correspondence_dispatch_record_id, x.respondent_contact_id },
                        principalTable: "correspondence_dispatch_records",
                        principalColumns: new[] { "firm_id", "practice_client_id", "id", "recipient_contact_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_engagement_letter_acceptance_evidence_users_firm_id_recorde~",
                        columns: x => new { x.firm_id, x.recorded_by_user_id },
                        principalTable: "users",
                        principalColumns: new[] { "firm_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "engagement_letter_authorization_evidence",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    firm_id = table.Column<Guid>(type: "uuid", nullable: false),
                    commercial_document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    letter_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    authorized_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    authorized_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    request_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_engagement_letter_authorization_evidence", x => x.id);
                    table.CheckConstraint("ck_engagement_letter_authorization_evidence_values", "letter_sha256 ~ '^[a-f0-9]{64}$' AND request_hash ~ '^[a-f0-9]{64}$'");
                    table.ForeignKey(
                        name: "FK_engagement_letter_authorization_evidence_commercial_documen~",
                        columns: x => new { x.firm_id, x.commercial_document_id },
                        principalTable: "commercial_documents",
                        principalColumns: new[] { "firm_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_engagement_letter_authorization_evidence_users_firm_id_auth~",
                        columns: x => new { x.firm_id, x.authorized_by_user_id },
                        principalTable: "users",
                        principalColumns: new[] { "firm_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_correspondence_dispatch_records_firm_id_practice_client_id~1",
                table: "correspondence_dispatch_records",
                columns: new[] { "firm_id", "practice_client_id", "recipient_routing_id", "recipient_contact_id" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_correspondence_dispatch_content",
                table: "correspondence_dispatch_records",
                sql: "length(recipient_name) > 0 AND length(recipient_email) > 0 AND length(document_type) > 0 AND length(document_reference) > 0 AND document_sha256 ~ '^[a-f0-9]{64}$' AND document_revision >= 1 AND ((recipient_routing_id IS NULL AND recipient_authority_basis IS NULL) OR (recipient_routing_id IS NOT NULL AND recipient_authority_basis IS NOT NULL AND length(trim(recipient_authority_basis)) > 0 AND purpose = 'COMMERCIAL' AND was_overridden = false)) AND ((dispatch_channel IS NULL AND dispatch_evidence_reference IS NULL) OR (dispatch_channel IS NOT NULL AND dispatch_evidence_reference IS NOT NULL AND dispatch_channel IN ('EMAIL','SIGNED_LETTER','IN_PERSON','PHONE') AND length(trim(dispatch_evidence_reference)) BETWEEN 1 AND 1000))");

            migrationBuilder.CreateIndex(
                name: "IX_engagement_letter_acceptance_evidence_firm_id_commercial_do~",
                table: "engagement_letter_acceptance_evidence",
                columns: new[] { "firm_id", "commercial_document_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_engagement_letter_acceptance_evidence_firm_id_practice_clie~",
                table: "engagement_letter_acceptance_evidence",
                columns: new[] { "firm_id", "practice_client_id", "correspondence_dispatch_record_id", "respondent_contact_id" });

            migrationBuilder.CreateIndex(
                name: "IX_engagement_letter_acceptance_evidence_firm_id_recorded_by_u~",
                table: "engagement_letter_acceptance_evidence",
                columns: new[] { "firm_id", "recorded_by_user_id", "request_hash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_engagement_letter_authorization_evidence_firm_id_authorized~",
                table: "engagement_letter_authorization_evidence",
                columns: new[] { "firm_id", "authorized_by_user_id", "request_hash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_engagement_letter_authorization_evidence_firm_id_commercial~",
                table: "engagement_letter_authorization_evidence",
                columns: new[] { "firm_id", "commercial_document_id" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_correspondence_dispatch_routing_scope",
                table: "correspondence_dispatch_records",
                columns: new[] { "firm_id", "practice_client_id", "recipient_routing_id", "recipient_contact_id" },
                principalTable: "client_contact_routings",
                principalColumns: new[] { "firm_id", "practice_client_id", "id", "client_contact_id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql(
                """
                CREATE OR REPLACE FUNCTION guard_engagement_letter_evidence_mutation()
                RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  RAISE EXCEPTION 'Engagement letter authorization and acceptance evidence is append-only.' USING ERRCODE = '55000';
                END;
                $$;

                CREATE OR REPLACE FUNCTION reject_engagement_letter_evidence_truncate()
                RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  RAISE EXCEPTION 'Engagement letter authorization and acceptance evidence cannot be truncated.' USING ERRCODE = '55000';
                END;
                $$;

                CREATE OR REPLACE FUNCTION guard_engagement_letter_dispatch_mutation()
                RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  RAISE EXCEPTION 'Engagement letter dispatch evidence is append-only.' USING ERRCODE = '55000';
                END;
                $$;

                CREATE OR REPLACE FUNCTION reject_correspondence_dispatch_truncate()
                RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  RAISE EXCEPTION 'Correspondence dispatch records cannot be truncated.' USING ERRCODE = '55000';
                END;
                $$;

                CREATE TRIGGER trg_engagement_letter_authorization_evidence_append_only
                  BEFORE UPDATE OR DELETE ON engagement_letter_authorization_evidence
                  FOR EACH ROW EXECUTE FUNCTION guard_engagement_letter_evidence_mutation();
                CREATE TRIGGER trg_engagement_letter_acceptance_evidence_append_only
                  BEFORE UPDATE OR DELETE ON engagement_letter_acceptance_evidence
                  FOR EACH ROW EXECUTE FUNCTION guard_engagement_letter_evidence_mutation();
                CREATE TRIGGER trg_engagement_letter_dispatch_append_only
                  BEFORE UPDATE OR DELETE ON correspondence_dispatch_records
                  FOR EACH ROW WHEN (OLD.document_type = 'ENGAGEMENT_LETTER')
                  EXECUTE FUNCTION guard_engagement_letter_dispatch_mutation();
                CREATE TRIGGER trg_engagement_letter_authorization_evidence_no_truncate
                  BEFORE TRUNCATE ON engagement_letter_authorization_evidence
                  FOR EACH STATEMENT EXECUTE FUNCTION reject_engagement_letter_evidence_truncate();
                CREATE TRIGGER trg_engagement_letter_acceptance_evidence_no_truncate
                  BEFORE TRUNCATE ON engagement_letter_acceptance_evidence
                  FOR EACH STATEMENT EXECUTE FUNCTION reject_engagement_letter_evidence_truncate();
                CREATE TRIGGER trg_correspondence_dispatch_records_no_truncate
                  BEFORE TRUNCATE ON correspondence_dispatch_records
                  FOR EACH STATEMENT EXECUTE FUNCTION reject_correspondence_dispatch_truncate();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                LOCK TABLE engagement_letter_authorization_evidence, engagement_letter_acceptance_evidence,
                  correspondence_dispatch_records IN ACCESS EXCLUSIVE MODE;
                DO $$
                BEGIN
                  IF EXISTS (SELECT 1 FROM engagement_letter_authorization_evidence)
                    OR EXISTS (SELECT 1 FROM engagement_letter_acceptance_evidence)
                    OR EXISTS (SELECT 1 FROM correspondence_dispatch_records
                      WHERE recipient_routing_id IS NOT NULL OR recipient_authority_basis IS NOT NULL OR
                        dispatch_channel IS NOT NULL OR dispatch_evidence_reference IS NOT NULL) THEN
                    RAISE EXCEPTION 'Retained engagement letter authorization, acceptance or dispatch evidence prevents rollback.'
                      USING ERRCODE = '55000';
                  END IF;
                END;
                $$;
                """);

            migrationBuilder.Sql(
                """
                DROP TRIGGER IF EXISTS trg_engagement_letter_authorization_evidence_no_truncate ON engagement_letter_authorization_evidence;
                DROP TRIGGER IF EXISTS trg_engagement_letter_acceptance_evidence_no_truncate ON engagement_letter_acceptance_evidence;
                DROP TRIGGER IF EXISTS trg_engagement_letter_authorization_evidence_append_only ON engagement_letter_authorization_evidence;
                DROP TRIGGER IF EXISTS trg_engagement_letter_acceptance_evidence_append_only ON engagement_letter_acceptance_evidence;
                DROP TRIGGER IF EXISTS trg_engagement_letter_dispatch_append_only ON correspondence_dispatch_records;
                DROP TRIGGER IF EXISTS trg_correspondence_dispatch_records_no_truncate ON correspondence_dispatch_records;
                DROP FUNCTION IF EXISTS reject_engagement_letter_evidence_truncate();
                DROP FUNCTION IF EXISTS guard_engagement_letter_evidence_mutation();
                DROP FUNCTION IF EXISTS guard_engagement_letter_dispatch_mutation();
                DROP FUNCTION IF EXISTS reject_correspondence_dispatch_truncate();
                """);

            migrationBuilder.DropForeignKey(
                name: "fk_correspondence_dispatch_routing_scope",
                table: "correspondence_dispatch_records");

            migrationBuilder.DropTable(
                name: "engagement_letter_acceptance_evidence");

            migrationBuilder.DropTable(
                name: "engagement_letter_authorization_evidence");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_correspondence_dispatch_recipient_scope",
                table: "correspondence_dispatch_records");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_correspondence_dispatch_records_firm_id_id",
                table: "correspondence_dispatch_records");

            migrationBuilder.DropIndex(
                name: "IX_correspondence_dispatch_records_firm_id_practice_client_id~1",
                table: "correspondence_dispatch_records");

            migrationBuilder.DropCheckConstraint(
                name: "ck_correspondence_dispatch_content",
                table: "correspondence_dispatch_records");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_commercial_documents_firm_id_id",
                table: "commercial_documents");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_client_contact_routings_contact_scope",
                table: "client_contact_routings");

            migrationBuilder.DropColumn(
                name: "dispatch_evidence_reference",
                table: "correspondence_dispatch_records");

            migrationBuilder.DropColumn(
                name: "dispatch_channel",
                table: "correspondence_dispatch_records");

            migrationBuilder.DropColumn(
                name: "recipient_authority_basis",
                table: "correspondence_dispatch_records");

            migrationBuilder.DropColumn(
                name: "recipient_routing_id",
                table: "correspondence_dispatch_records");

            migrationBuilder.AddCheckConstraint(
                name: "ck_correspondence_dispatch_content",
                table: "correspondence_dispatch_records",
                sql: "length(recipient_name) > 0 AND length(recipient_email) > 0 AND length(document_type) > 0 AND length(document_reference) > 0 AND length(document_sha256) = 64 AND document_revision >= 1");
        }
    }
}
