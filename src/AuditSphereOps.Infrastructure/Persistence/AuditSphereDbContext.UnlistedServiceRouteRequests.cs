using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Security;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Infrastructure.Persistence;

public sealed partial class AuditSphereDbContext
{
  private static void ConfigureUnlistedServiceRouteRequests(ModelBuilder b)
  {
    var request = b.Entity<UnlistedServiceRouteRequest>();
    request.HasAlternateKey(x => new { x.FirmId, x.Id })
      .HasName("AK_unlisted_service_route_requests_firm_id_id");
    request.Property(x => x.RequestSha256).HasMaxLength(64);
    request.Property(x => x.RequestedServiceName).HasMaxLength(100);
    request.Property(x => x.ServiceSummary).HasMaxLength(4000);
    request.Property(x => x.ProspectiveLegalName).HasMaxLength(300);
    request.Property(x => x.ProspectiveRegistrationNumber).HasMaxLength(64);
    request.Property(x => x.ProspectiveJurisdiction).HasMaxLength(100);
    request.Property(x => x.EntityScope).HasMaxLength(10000);
    request.Property(x => x.PeriodStart).HasMaxLength(10);
    request.Property(x => x.PeriodEnd).HasMaxLength(10);
    request.HasIndex(x => new { x.FirmId, x.RequestId }).IsUnique()
      .HasDatabaseName("ux_unlisted_service_route_request_idempotency");
    request.HasIndex(x => new { x.FirmId, x.LeadId, x.SubmittedAt, x.Id })
      .HasDatabaseName("ix_unlisted_service_route_request_lead");
    request.HasIndex(x => new { x.FirmId, x.SubmittedByUserId })
      .HasDatabaseName("ix_unlisted_service_route_request_submitter");
    request.HasOne<Lead>().WithMany().HasForeignKey(x => new { x.FirmId, x.LeadId })
      .HasPrincipalKey(x => new { x.FirmId, x.Id }).OnDelete(DeleteBehavior.Restrict)
      .HasConstraintName("fk_unlisted_service_route_request_lead");
    request.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.FirmId, x.SubmittedByUserId })
      .HasPrincipalKey(x => new { x.FirmId, x.Id }).OnDelete(DeleteBehavior.Restrict)
      .HasConstraintName("fk_unlisted_service_route_request_submitter");
    request.ToTable("unlisted_service_route_requests", t => t.HasCheckConstraint("ck_unlisted_service_route_request_values",
      "request_id <> '00000000-0000-0000-0000-000000000000'::uuid AND request_sha256 ~ '^[0-9a-f]{64}$' " +
      "AND length(trim(requested_service_name)) BETWEEN 1 AND 100 AND length(trim(service_summary)) BETWEEN 1 AND 4000 " +
      "AND length(trim(prospective_legal_name)) BETWEEN 1 AND 300 " +
      "AND (prospective_registration_number IS NULL OR length(trim(prospective_registration_number)) BETWEEN 1 AND 64) " +
      "AND (prospective_jurisdiction IS NULL OR length(trim(prospective_jurisdiction)) BETWEEN 1 AND 100) " +
      "AND length(trim(entity_scope)) BETWEEN 1 AND 10000 AND length(period_start) = 10 AND length(period_end) = 10 " +
      "AND period_start <= period_end"));

    var decision = b.Entity<UnlistedServiceRouteDecision>();
    decision.HasAlternateKey(x => new { x.FirmId, x.Id })
      .HasName("AK_unlisted_service_route_decisions_firm_id_id");
    decision.Property(x => x.RequestSha256).HasMaxLength(64);
    decision.Property(x => x.Decision).HasMaxLength(30);
    decision.Property(x => x.Rationale).HasMaxLength(2000);
    decision.HasIndex(x => new { x.FirmId, x.RequestId }).IsUnique()
      .HasDatabaseName("ux_unlisted_service_route_decision_idempotency");
    decision.HasIndex(x => new { x.FirmId, x.ServiceRouteRequestId }).IsUnique()
      .HasDatabaseName("ux_unlisted_service_route_decision_once");
    decision.HasIndex(x => new { x.FirmId, x.DecidedByUserId })
      .HasDatabaseName("ix_unlisted_service_route_decision_partner");
    decision.HasOne<UnlistedServiceRouteRequest>().WithMany()
      .HasForeignKey(x => new { x.FirmId, x.ServiceRouteRequestId })
      .HasPrincipalKey(x => new { x.FirmId, x.Id }).OnDelete(DeleteBehavior.Restrict)
      .HasConstraintName("fk_unlisted_service_route_decision_request");
    decision.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.FirmId, x.DecidedByUserId })
      .HasPrincipalKey(x => new { x.FirmId, x.Id }).OnDelete(DeleteBehavior.Restrict)
      .HasConstraintName("fk_unlisted_service_route_decision_partner");
    decision.ToTable("unlisted_service_route_decisions", t => t.HasCheckConstraint("ck_unlisted_service_route_decision_values",
      "request_id <> '00000000-0000-0000-0000-000000000000'::uuid AND request_sha256 ~ '^[0-9a-f]{64}$' " +
      "AND decision IN ('APPROVE_FOR_PROFILE','REJECT') AND length(trim(rationale)) BETWEEN 1 AND 2000"));
  }
}
