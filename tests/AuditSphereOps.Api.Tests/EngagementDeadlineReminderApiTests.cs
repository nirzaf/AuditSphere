using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using AuditSphereOps.Application.Practice;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Tests;
using AuditSphereOps.Infrastructure.Persistence;
using AuditSphereOps.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AuditSphereOps.Api.Tests;

public sealed class EngagementDeadlineReminderApiTests
{
  [Fact]
  public async Task AuthorizedStaffReadsScopedRemindersWithoutCreatingWritesAndSessionRevocationReturns401()
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("API-DEADLINE-REMINDERS");
    var f = await PbcSeed.SeedAsync(pg);
    var foreign = await PbcSeed.SeedAsync(pg);
    var actor = PbcSeed.Actor(f.Admin, "Administrator");
    var today = DateOnly.FromDateTime(DateTime.UtcNow);
    var dueDate = today.AddDays(7);
    var overdueDate = today.AddDays(-30);
    Guid taskId, overdueTaskId;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var task = await EngagementWorkflowTaskService.CreateAsync(db, actor, f.EngagementId,
        new("API deadline reminder", WorkflowTaskPhases.AuditPlanning, 1,
          dueDate, IdempotencyKey: Guid.NewGuid()));
      Assert.True(task.Succeeded, task.Message);
      taskId = task.Value;
      var overdueTask = await EngagementWorkflowTaskService.CreateAsync(db, actor, f.EngagementId,
        new("API 30-day overdue deadline reminder", WorkflowTaskPhases.AuditPlanning, 2,
          overdueDate, IdempotencyKey: Guid.NewGuid()));
      Assert.True(overdueTask.Succeeded, overdueTask.Message);
      overdueTaskId = overdueTask.Value;
    }

    using var factory = Factory(pg, f.Admin);
    using var client = factory.CreateClient(new() { AllowAutoRedirect = false });
    var path = PathFor(f.EngagementId);
    const string calendarPath = "/api/ui/portfolio/deadlines?days=7&timing=overdue";
    Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
    Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(calendarPath)).StatusCode);
    await SignIn(client);
    using var calendar = await client.GetAsync(calendarPath);
    Assert.Equal(HttpStatusCode.OK, calendar.StatusCode);
    Assert.True(calendar.Headers.CacheControl!.NoStore);
    Assert.Equal(overdueTaskId, Assert.Single((await calendar.Content.ReadFromJsonAsync<PortfolioDeadlinePage>())!.Items).SourceId);
    Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/ui/portfolio/deadlines?days=1")).StatusCode);
    using var first = await client.GetAsync(path);
    Assert.Equal(HttpStatusCode.OK, first.StatusCode);
    Assert.True(first.Headers.CacheControl!.NoStore);
    var firstBody = await first.Content.ReadFromJsonAsync<EngagementDeadlineReminders>();
    Assert.Equal(f.EngagementId, firstBody!.EngagementId);
    Assert.Equal(2, firstBody.Items.Count);
    var reminder = Assert.Single(firstBody.Items, x => x.SourceId == taskId);
    Assert.Equal("TASK_DUE", reminder.Kind);
    Assert.Equal(dueDate, reminder.DueDate);
    Assert.Equal("UPCOMING", reminder.Tone);
    Assert.Equal($"/app/work?engagementId={f.EngagementId:D}&taskId={taskId:D}", reminder.SourceHref);
    var overdueReminder = Assert.Single(firstBody.Items, x => x.SourceId == overdueTaskId);
    Assert.Equal("TASK_DUE", overdueReminder.Kind);
    Assert.Equal(overdueDate, overdueReminder.DueDate);
    Assert.Equal("OVERDUE", overdueReminder.Tone);
    Assert.Equal($"/app/work?engagementId={f.EngagementId:D}&taskId={overdueTaskId:D}", overdueReminder.SourceHref);
    using var repeat = await client.GetAsync(path);
    Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
    Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.PostAsync(path, JsonContent.Create(new { }))).StatusCode);

    using var clientFactory = Factory(pg, f.Client);
    using var clientUser = clientFactory.CreateClient(new() { AllowAutoRedirect = false });
    await SignIn(clientUser);
    Assert.Equal(HttpStatusCode.Forbidden, (await clientUser.GetAsync(path)).StatusCode);
    Assert.Equal(HttpStatusCode.Forbidden, (await clientUser.GetAsync(calendarPath)).StatusCode);
    using var foreignFactory = Factory(pg, foreign.Admin);
    using var foreignUser = foreignFactory.CreateClient(new() { AllowAutoRedirect = false });
    await SignIn(foreignUser);
    Assert.Equal(HttpStatusCode.Forbidden, (await foreignUser.GetAsync(path)).StatusCode);

    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      Assert.Equal(1, await db.WorkflowTaskActivities.CountAsync(x => x.WorkTaskId == taskId));
      Assert.Equal(1, await db.WorkflowTaskActivities.CountAsync(x => x.WorkTaskId == overdueTaskId));
      Assert.Empty(await db.PbcReminderReceipts.ToListAsync());
      Assert.Empty(await db.PbcCommunications.ToListAsync());
      Assert.Empty(await db.DurableOperations.ToListAsync());
      await db.Users.Where(x => x.Id == f.Admin.Id)
        .ExecuteUpdateAsync(s => s.SetProperty(x => x.SessionEpoch, x => x.SessionEpoch + 1));
    }
    Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
    Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(calendarPath)).StatusCode);
  }

  [Fact]
  public async Task DisabledWorkflowExperienceReturnsTheQueueScopeDenial()
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("API-DEADLINE-REMINDERS-OFF");
    var f = await PbcSeed.SeedAsync(pg);
    using var factory = Factory(pg, f.Admin, enabled: false);
    using var client = factory.CreateClient(new() { AllowAutoRedirect = false });
    await SignIn(client);
    using var response = await client.GetAsync(PathFor(f.EngagementId));
    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    var body = await response.Content.ReadAsStringAsync();
    Assert.Contains("scope.denied", body, StringComparison.Ordinal);
    Assert.Contains("Workflow task experience is not enabled on this server.", body, StringComparison.Ordinal);
    Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/ui/portfolio/deadlines")).StatusCode);
  }

  [Fact]
  [Trait("CompletionUnit", "WU-015")]
  public async Task ReminderReadDiscardsMaterializedRowsWhenGrantIsRevokedBeforeFinalAuthorization()
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("API-DEADLINE-REMINDERS-LATE-REVOKE");
    var f = await PbcSeed.SeedAsync(pg);
    const string taskTitle = "Synthetic reminder hidden after grant revocation";
    Guid taskId;
    await using (var setup = new AuditSphereDbContext(pg.Options))
    {
      var task = await EngagementWorkflowTaskService.CreateAsync(setup, PbcSeed.Actor(f.Admin, "Administrator"),
        f.EngagementId, new(taskTitle, WorkflowTaskPhases.AuditPlanning, 1,
          DateOnly.FromDateTime(DateTime.UtcNow), IdempotencyKey: Guid.NewGuid()));
      Assert.True(task.Succeeded, task.Message);
      taskId = task.Value;
      var today = DateOnly.FromDateTime(DateTime.UtcNow);
      await setup.Engagements.Where(engagement => engagement.Id == f.EngagementId)
        .ExecuteUpdateAsync(update => update.SetProperty(engagement => engagement.PeriodEnd,
          today.AddDays(-180).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
      var milestones = await StatutoryMilestoneService.SaveMilestonesAsync(setup,
        PbcSeed.Actor(f.Admin, "Administrator"), new(f.EngagementId, today.AddDays(-50),
          today.AddDays(-160), today.AddDays(-140), today.AddDays(-120), "Synthetic reminder race fixture."));
      Assert.True(milestones.Succeeded, milestones.Message);
    }

    var interceptor = new RevokeStaffGrantAfterTaskRows(async () =>
    {
      await using var writer = new AuditSphereDbContext(pg.Options);
      return await writer.RoleGrants.Where(grant => grant.FirmId == f.FirmId && grant.UserId == f.Staff.Id &&
          grant.Role == "Staff" && grant.ClientId == f.ClientId && grant.EngagementId == f.EngagementId &&
          grant.RevokedAt == null)
        .ExecuteUpdateAsync(update => update.SetProperty(grant => grant.RevokedAt, DateTimeOffset.UtcNow));
    });
    using var factory = Factory(pg, f.Staff, interceptor: interceptor);
    using var client = factory.CreateClient(new() { AllowAutoRedirect = false });
    await SignIn(client);
    var path = PathFor(f.EngagementId);

    using (var allowed = await client.GetAsync(path))
    {
      Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
      var allowedBody = await allowed.Content.ReadAsStringAsync();
      Assert.Contains(taskTitle, allowedBody, StringComparison.Ordinal);
      Assert.Contains(taskId.ToString("D"), allowedBody, StringComparison.OrdinalIgnoreCase);
    }

    interceptor.Arm();
    using var revoked = await client.GetAsync(path);
    var revokedBody = await revoked.Content.ReadAsStringAsync();
    Assert.True(interceptor.TaskRowsRead, "The bounded task rows must be read before the staff grant is revoked.");
    Assert.True(interceptor.MilestonePlanRead, "The milestone projection must be read before the staff grant is revoked.");
    Assert.True(interceptor.Fired, "The staff grant must be revoked before the query's final authorization check.");
    Assert.Equal(1, interceptor.RevokedGrantCount);
    Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
    Assert.DoesNotContain(taskTitle, revokedBody, StringComparison.Ordinal);
    Assert.DoesNotContain(taskId.ToString("D"), revokedBody, StringComparison.OrdinalIgnoreCase);
  }

  private static string PathFor(Guid engagementId) => $"/api/ui/engagements/{engagementId}/deadline-reminders";

  private static StandaloneApiApplicationFactory Factory(OwnedPostgresDatabase pg,
    AuditSphereOps.Domain.Security.AppUser user, bool enabled = true, DbCommandInterceptor? interceptor = null)
  {
    var settings = new Dictionary<string, string?>
    {
      ["ConnectionStrings:AuditSphere"] = pg.ConnectionString,
      ["DevelopmentIdentity:Enabled"] = "true",
      ["DevelopmentIdentity:Subject"] = user.Subject,
      ["DevelopmentIdentity:TenantId"] = user.TenantId,
      ["ExternalEffects:Enabled"] = "false",
      ["Application:AllowSimulationAdapters"] = "true",
      ["WorkflowExperience:Enabled"] = enabled.ToString()
    };
    if (interceptor is null) return new(settings);
    return new(settings, services =>
    {
      services.RemoveAll<IDbContextFactory<AuditSphereDbContext>>();
      services.AddSingleton<IDbContextFactory<AuditSphereDbContext>>(
        new InterceptingContextFactory(new DbContextOptionsBuilder<AuditSphereDbContext>(pg.Options)
          .AddInterceptors(interceptor).Options));
    });
  }

  private sealed class RevokeStaffGrantAfterTaskRows(Func<Task<int>> revoke) : DbCommandInterceptor
  {
    private int armed;
    private int taskRowsRead;
    private int milestonePlanRead;
    private int fired;
    private int revokedGrantCount;

    public bool TaskRowsRead => Volatile.Read(ref taskRowsRead) == 1;
    public bool MilestonePlanRead => Volatile.Read(ref milestonePlanRead) == 1;
    public bool Fired => Volatile.Read(ref fired) == 1;
    public int RevokedGrantCount => Volatile.Read(ref revokedGrantCount);

    public void Arm()
    {
      Interlocked.Exchange(ref taskRowsRead, 0);
      Interlocked.Exchange(ref milestonePlanRead, 0);
      Interlocked.Exchange(ref fired, 0);
      Interlocked.Exchange(ref revokedGrantCount, 0);
      Volatile.Write(ref armed, 1);
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,
      CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
      var sql = command.CommandText;
      if (Volatile.Read(ref armed) == 1 &&
          sql.Contains("work_tasks", StringComparison.OrdinalIgnoreCase) &&
          sql.Contains("workflow_task_bindings", StringComparison.OrdinalIgnoreCase) &&
          sql.Contains("ORDER BY", StringComparison.OrdinalIgnoreCase) &&
          sql.Contains("LIMIT", StringComparison.OrdinalIgnoreCase) &&
          !sql.Contains("pbc_requests", StringComparison.OrdinalIgnoreCase))
        Interlocked.Exchange(ref taskRowsRead, 1);
      if (Volatile.Read(ref armed) == 1 &&
          sql.Contains("engagement_milestone_plans", StringComparison.OrdinalIgnoreCase))
        Interlocked.Exchange(ref milestonePlanRead, 1);
      return ValueTask.FromResult(result);
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
      CommandEventData eventData, InterceptionResult<DbDataReader> result,
      CancellationToken cancellationToken = default)
    {
      if (Volatile.Read(ref armed) == 1 && TaskRowsRead && MilestonePlanRead &&
          command.CommandText.Contains("role_grants", StringComparison.OrdinalIgnoreCase) &&
          Interlocked.CompareExchange(ref fired, 1, 0) == 0)
        Volatile.Write(ref revokedGrantCount, await revoke());
      return result;
    }
  }

  private sealed class InterceptingContextFactory(DbContextOptions<AuditSphereDbContext> options)
    : IDbContextFactory<AuditSphereDbContext>
  {
    public AuditSphereDbContext CreateDbContext() => new(options);
  }

  private static async Task<string> SignIn(HttpClient client)
  {
    await client.GetAsync("/auth/sign-in");
    using var session = await client.GetAsync("/api/ui/session");
    return Uri.UnescapeDataString(session.Headers.GetValues("Set-Cookie").Single(x =>
      x.StartsWith("XSRF-TOKEN=", StringComparison.Ordinal)).Split(';')[0]["XSRF-TOKEN=".Length..]);
  }
}
