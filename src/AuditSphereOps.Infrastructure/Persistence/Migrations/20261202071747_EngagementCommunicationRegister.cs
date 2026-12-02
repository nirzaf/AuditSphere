using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuditSphereOps.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EngagementCommunicationRegister : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "engagement_communication_notes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    firm_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<Guid>(type: "uuid", nullable: false),
                    engagement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    author_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    occurred_on = table.Column<DateOnly>(type: "date", nullable: false),
                    subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    notes = table.Column<string>(type: "character varying(6000)", maxLength: 6000, nullable: false),
                    correspondence_reference = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: true),
                    commitment = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    follow_up_on = table.Column<DateOnly>(type: "date", nullable: true),
                    responsible_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    recorded_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_engagement_communication_notes", x => x.id);
                    table.CheckConstraint("ck_eng_communication_note_fields", "kind IN ('MEETING','PHONE_CALL','CORRESPONDENCE') AND length(btrim(subject)) > 0 AND length(btrim(notes)) > 0 AND request_digest ~ '^[a-f0-9]{64}$' AND (kind <> 'CORRESPONDENCE' OR length(btrim(coalesce(correspondence_reference,''))) > 0) AND ((follow_up_on IS NULL AND responsible_user_id IS NULL) OR  (follow_up_on IS NOT NULL AND follow_up_on >= occurred_on AND responsible_user_id IS NOT NULL AND length(btrim(coalesce(commitment,''))) > 0))");
                    table.ForeignKey(
                        name: "FK_engagement_communication_notes_engagements_firm_id_client_i~",
                        columns: x => new { x.firm_id, x.client_id, x.engagement_id },
                        principalTable: "engagements",
                        principalColumns: new[] { "firm_id", "practice_client_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_engagement_communication_notes_users_firm_id_author_user_id",
                        columns: x => new { x.firm_id, x.author_user_id },
                        principalTable: "users",
                        principalColumns: new[] { "firm_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_engagement_communication_notes_users_firm_id_responsible_us~",
                        columns: x => new { x.firm_id, x.responsible_user_id },
                        principalTable: "users",
                        principalColumns: new[] { "firm_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_eng_communication_note_timeline",
                table: "engagement_communication_notes",
                columns: new[] { "firm_id", "engagement_id", "occurred_on", "recorded_at_utc", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_engagement_communication_notes_firm_id_author_user_id",
                table: "engagement_communication_notes",
                columns: new[] { "firm_id", "author_user_id" });

            migrationBuilder.CreateIndex(
                name: "IX_engagement_communication_notes_firm_id_client_id_engagement~",
                table: "engagement_communication_notes",
                columns: new[] { "firm_id", "client_id", "engagement_id" });

            migrationBuilder.CreateIndex(
                name: "IX_engagement_communication_notes_firm_id_responsible_user_id",
                table: "engagement_communication_notes",
                columns: new[] { "firm_id", "responsible_user_id" });

            migrationBuilder.CreateIndex(
                name: "ux_eng_communication_note_request",
                table: "engagement_communication_notes",
                columns: new[] { "firm_id", "engagement_id", "author_user_id", "request_id" },
                unique: true);

            migrationBuilder.Sql("""
                CREATE FUNCTION guard_engagement_communication_note() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'engagement communication notes are append-only';
                END;
                $$;
                CREATE TRIGGER engagement_communication_note_immutable
                BEFORE UPDATE OR DELETE ON engagement_communication_notes
                FOR EACH ROW EXECUTE FUNCTION guard_engagement_communication_note();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM engagement_communication_notes) THEN
                        RAISE EXCEPTION 'retained engagement communication notes prevent downgrade';
                    END IF;
                END;
                $$;
                """);
            migrationBuilder.DropTable(
                name: "engagement_communication_notes");
            migrationBuilder.Sql("DROP FUNCTION guard_engagement_communication_note();");
        }
    }
}
