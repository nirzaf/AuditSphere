using System.Data.Common;
using AuditSphereOps.Application.Audit;
using AuditSphereOps.Application.Completion;
using AuditSphereOps.Application.Records;
using AuditSphereOps.Domain.Audit;
using AuditSphereOps.Domain.Records;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Completion;
using AuditSphereOps.Domain.Shared;
using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace AuditSphereOps.Domain.Tests;

public sealed partial class AuditDeliverablesTests
{
  [Theory]
  [InlineData("criticality")]
  [InlineData("review-note")]
  [InlineData("document-lock")]
  [Trait("CompletionUnit", "WU-015")]
  public async Task ProfessionalWriteWaitsForConcurrentFreezeAndIsRefusedAfterItCommits(string operation)
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var world = await SeedAsync(pg, prepareHoldingRecipient: operation == "criticality");
    var manager = world.A("manager", "Manager");
    Guid? confirmationId = null;
    if (operation == "criticality")
    {
      await using var setup = new AuditSphereDbContext(pg.Options);
      confirmationId = await CreateSupportedDispatchedConfirmationAsync(setup, world,
        AuditAreaCodes.CashBank, "ACC-BANK", 500_000m, "Synthetic bank", "Verified channel", "SYNTHETIC-DISPATCH");
    }
    await SignedReportAsync(pg, world);

    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    var ct = timeout.Token;
    var freezeBarrier = new PauseAfterEngagementWriteLock();
    var freezeOptions = new DbContextOptionsBuilder<AuditSphereDbContext>(pg.Options).AddInterceptors(freezeBarrier).Options;
    await using var freezer = new AuditSphereDbContext(freezeOptions);
    await using var transaction = await freezer.Database.BeginTransactionAsync(ct);
    await freezer.Database.OpenConnectionAsync(ct);
    var freeze = await freezer.EngagementFileFreezes.SingleAsync(x => x.EngagementId == world.EngagementId, ct);
    var freezerPid = await freezer.Database.SqlQuery<int>($"SELECT pg_backend_pid() AS \"Value\"").SingleAsync(ct);
    var freezing = FileFreezeService.FreezeAsync(freezer, freeze.Id, freeze.Revision, DateTimeOffset.UtcNow, ct,
      earlyByPartner: true);

    var actionLock = new ObserveEngagementWriteLock();
    var actionOptions = new DbContextOptionsBuilder<AuditSphereDbContext>(pg.Options).AddInterceptors(actionLock).Options;
    await using var actionDb = new AuditSphereDbContext(actionOptions);
    await actionDb.Database.OpenConnectionAsync(ct);
    var actionPid = await actionDb.Database.SqlQuery<int>($"SELECT pg_backend_pid() AS \"Value\"").SingleAsync(ct);
    await using var observer = new AuditSphereDbContext(pg.Options);
    await observer.Database.OpenConnectionAsync(ct);

    Task<CommandResult> mutation = Task.FromResult(CommandResult.Fail("test.not-started", "Not started."));
    async Task<CommandResult> RunMutationAsync()
    {
      if (operation == "criticality")
        return await AuditDeliverableService.SetConfirmationCriticalityAsync(actionDb, manager, confirmationId!.Value, true,
          "Synthetic race fixture: a concurrent archive freeze owns the engagement lock.", ct);
      if (operation == "review-note")
      {
        var note = await ReviewNotesService.AddNoteAsync(actionDb, manager,
          new(world.ResultId, ReviewNoteFields.WorkPerformed,
            "Selected 25 invoices around year end and agreed them to dispatch notes.",
            "Synthetic review note for freeze-race coverage."), ct);
        return note.Succeeded ? CommandResult.Ok() : CommandResult.Fail(note.ErrorCode!, note.Message!);
      }
      var documentLock = await EngagementActivityQuery.LockAsync(actionDb, manager, world.EngagementId, "WP-A1", ct);
      return documentLock.Succeeded ? CommandResult.Ok() : CommandResult.Fail(documentLock.ErrorCode!, documentLock.Message!);
    }

    var freezeCommitted = false;
    try
    {
      await freezeBarrier.Requested.Task.WaitAsync(ct);
      mutation = RunMutationAsync();
      var first = await Task.WhenAny(actionLock.Requested.Task, mutation).WaitAsync(ct);
      Assert.True(ReferenceEquals(actionLock.Requested.Task, first),
        "The writer must lock the engagement before it checks freeze state or records a mutation.");
      await AssertBlockedByFreezeAsync(observer, mutation, actionPid, freezerPid, ct);

      freezeBarrier.Release();
      Assert.True(await freezing.WaitAsync(ct));
      await freezer.SaveChangesAsync(ct);
      await transaction.CommitAsync(ct);
      freezeCommitted = true;

      var refused = await mutation.WaitAsync(ct);
      Assert.False(refused.Succeeded);
      Assert.Equal(ErrorCodes.ProtectedState, refused.ErrorCode);
    }
    finally
    {
      freezeBarrier.Release();
      if (!freezing.IsCompleted)
      {
        try { await freezing.WaitAsync(TimeSpan.FromSeconds(10)); }
        catch { /* Keep the primary assertion while allowing blocked work to unwind. */ }
      }
      if (freezing.IsCompletedSuccessfully && !freezeCommitted)
      {
        try
        {
          await freezer.SaveChangesAsync(CancellationToken.None);
          await transaction.CommitAsync(CancellationToken.None);
          freezeCommitted = true;
        }
        catch { /* Preserve the primary assertion if the isolated freeze fixture cannot commit. */ }
      }
      if (!mutation.IsCompleted)
      {
        try { await mutation.WaitAsync(TimeSpan.FromSeconds(10)); }
        catch { /* Keep the primary assertion while allowing blocked work to unwind. */ }
      }
    }

    await using var proof = new AuditSphereDbContext(pg.Options);
    Assert.Equal(FileFreezeStates.Frozen, (await proof.EngagementFileFreezes.SingleAsync(x => x.EngagementId == world.EngagementId, ct)).State);
    if (operation == "criticality")
      Assert.Empty(await proof.ConfirmationCriticalities.Where(x => x.ConfirmationCaseId == confirmationId!.Value).ToListAsync(ct));
    else if (operation == "review-note")
      Assert.Empty(await proof.ProcedureReviewNotes.Where(x => x.ResultId == world.ResultId).ToListAsync(ct));
    else
      Assert.Empty(await proof.DocumentLocks.Where(x => x.EngagementId == world.EngagementId && x.DocumentKey == "WP-A1" && x.ReleasedAt == null).ToListAsync(ct));
    var expectedAction = operation switch
    {
      "criticality" => "set confirmation criticality",
      "review-note" => "add review note",
      _ => "lock WP-A1"
    };
    Assert.Single(await proof.FrozenAccessAttempts.Where(x => x.EngagementId == world.EngagementId &&
      x.ActorUserId == manager.UserId && x.Action == expectedAction).ToListAsync(ct));
  }

  private static async Task AssertBlockedByFreezeAsync(AuditSphereDbContext observer, Task mutation,
    int waiterPid, int freezerPid, CancellationToken ct)
  {
    while (!mutation.IsCompleted)
    {
      var blocked = await observer.Database.SqlQuery<bool>($"""
        SELECT EXISTS (
          SELECT 1 FROM pg_stat_activity
          WHERE pid = {waiterPid} AND wait_event_type = 'Lock'
            AND {freezerPid} = ANY(pg_blocking_pids(pid))
        ) AS "Value"
        """).SingleAsync(ct);
      if (blocked) return;
      await Task.Delay(20, ct);
    }
    Assert.Fail("The mutation completed while the concurrent freeze held the engagement row lock.");
  }

  private sealed class PauseAfterEngagementWriteLock : DbCommandInterceptor
  {
    private int reached;
    private readonly TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<bool> Requested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void Release() => release.TrySetResult(true);

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
      DbDataReader result, CancellationToken cancellationToken = default)
    {
      if (IsExclusiveEngagementLock(command) && Interlocked.Exchange(ref reached, 1) == 0)
      {
        Requested.TrySetResult(true);
        await release.Task.WaitAsync(cancellationToken);
      }
      return result;
    }
  }

  private sealed class ObserveEngagementWriteLock : DbCommandInterceptor
  {
    public TaskCompletionSource<bool> Requested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
      CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
      if (IsEngagementRowLock(command)) Requested.TrySetResult(true);
      return ValueTask.FromResult(result);
    }
  }

  private static bool IsExclusiveEngagementLock(DbCommand command) =>
    command.CommandText.Contains("FROM engagements", StringComparison.OrdinalIgnoreCase) &&
    command.CommandText.Contains("FOR UPDATE", StringComparison.OrdinalIgnoreCase);

  private static bool IsEngagementRowLock(DbCommand command) =>
    command.CommandText.Contains("FROM engagements", StringComparison.OrdinalIgnoreCase) &&
    (command.CommandText.Contains("FOR UPDATE", StringComparison.OrdinalIgnoreCase) ||
      command.CommandText.Contains("FOR SHARE", StringComparison.OrdinalIgnoreCase));

  [Theory]
  [InlineData("srm")]
  [InlineData("report")]
  [Trait("CompletionUnit", "WU-015")]
  public async Task DeliverableGeneration_DoesNotCommitAfterAuthorityRevocation(string operation)
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var world = await SeedAsync(pg);
    var manager = world.A("manager", "Manager");
    var kind = operation == "srm" ? DeliverableKinds.SummaryReviewMemorandum : DeliverableKinds.ManagementLetter;
    Guid managerGrantId;
    int priorCount;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      managerGrantId = await db.RoleGrants.AsNoTracking().Where(x => x.FirmId == world.FirmId &&
          x.UserId == manager.UserId && x.Role == "Manager" && x.RevokedAt == null)
        .OrderBy(x => x.EngagementId == world.EngagementId ? 0 : 1).Select(x => x.Id).FirstAsync();
      priorCount = await db.AuditDeliverables.CountAsync(x => x.FirmId == world.FirmId &&
        x.EngagementId == world.EngagementId && x.Kind == kind);
    }

    var lockObserver = new PauseAtFirmSafetyLock();
    var insertObserver = new PauseBeforeDeliverableInsert();
    var options = new DbContextOptionsBuilder<AuditSphereDbContext>(pg.Options)
      .AddInterceptors(lockObserver, insertObserver).Options;
    await using (var actionDb = new AuditSphereDbContext(options))
    {
      async Task<(bool Succeeded, string? ErrorCode)> RunAsync(CancellationToken ct)
      {
        if (operation == "srm")
        {
          var generated = await AuditDeliverableService.GenerateSummaryReviewMemorandumAsync(
            actionDb, manager, world.EngagementId, "Synthetic current reviewer recommendation.", ct);
          return (generated.Succeeded, generated.ErrorCode);
        }

        var report = await AuditDeliverableService.GenerateReportAsync(
          actionDb, manager, world.EngagementId, DeliverableKinds.ManagementLetter, ct);
        return (report.Succeeded, report.ErrorCode);
      }

      using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
      var action = RunAsync(timeout.Token);
      try
      {
        var reached = await Task.WhenAny(action, lockObserver.Requested.Task, insertObserver.Requested.Task)
          .WaitAsync(timeout.Token);
        Assert.False(ReferenceEquals(action, reached),
          "Generation must reach the shared authority lock before persisting an artifact.");

        await using var revoker = new AuditSphereDbContext(pg.Options);
        var revoked = await RoleAdministrationService.RevokeRoleGrantAsync(revoker,
          world.A("administrator", "Administrator"),
          new(managerGrantId, Reason: $"Synthetic Manager authority revoked while {operation} generation is pending."), timeout.Token);
        Assert.True(revoked.Succeeded, revoked.Message);

        if (ReferenceEquals(lockObserver.Requested.Task, reached)) lockObserver.Release();
        else insertObserver.Release(); // baseline path can reach persistence without serializing authority changes

        var result = await action.WaitAsync(timeout.Token);
        Assert.False(result.Succeeded);
        Assert.Equal(ErrorCodes.GenerationStale, result.ErrorCode);
      }
      finally
      {
        lockObserver.Release();
        insertObserver.Release();
        if (!action.IsCompleted)
        {
          try { await action.WaitAsync(TimeSpan.FromSeconds(10)); }
          catch { /* Preserve the primary assertion while allowing blocked database work to unwind. */ }
        }
      }
    }

    await using var proof = new AuditSphereDbContext(pg.Options);
    Assert.NotNull((await proof.RoleGrants.SingleAsync(x => x.Id == managerGrantId)).RevokedAt);
    Assert.Equal(priorCount, await proof.AuditDeliverables.CountAsync(x => x.FirmId == world.FirmId &&
      x.EngagementId == world.EngagementId && x.Kind == kind));
  }

  private sealed class PauseBeforeDeliverableInsert : SaveChangesInterceptor
  {
    private int reached;
    private readonly TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<bool> Requested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Release() => release.TrySetResult(true);

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
      InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
      if (eventData.Context?.ChangeTracker.Entries<AuditDeliverable>().Any(x => x.State == EntityState.Added) == true &&
          Interlocked.Exchange(ref reached, 1) == 0)
      {
        Requested.TrySetResult(true);
        await release.Task.WaitAsync(cancellationToken);
      }
      return result;
    }
  }

  private sealed class PauseAtFirmSafetyLock : DbCommandInterceptor
  {
    private int reached;
    private readonly TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<bool> Requested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Release() => release.TrySetResult(true);

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
      CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
      if (command.CommandText.Contains("firm_safety_states", StringComparison.OrdinalIgnoreCase) &&
          command.CommandText.Contains("FOR UPDATE", StringComparison.OrdinalIgnoreCase) &&
          Interlocked.Exchange(ref reached, 1) == 0)
      {
        Requested.TrySetResult(true);
        await release.Task.WaitAsync(cancellationToken);
      }
      return result;
    }
  }
}
