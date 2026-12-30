/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using BCU_agent.Gui;
using BCU_agent.Host;
using BCU_agent.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace BCU_agent.Tests;

[TestClass]
public sealed class HostResultTests
{
    [TestMethod]
    public void Store_RoundtripsEnvelopeAndHistoryAtomically()
    {
        using var area = new TempDir();
        var store = new HostResultStore(area.Path);
        var attempt = Guid.NewGuid();
        var start = new DateTimeOffset(2026, 12, 31, 1, 0, 0, TimeSpan.Zero);
        var envelope = Envelope(attempt, start, start.AddSeconds(4), "Verified", "Result summary");
        store.Save(envelope);

        var latest = store.ReadLatest();
        Assert.IsTrue(latest.Available, latest.UnavailableReason);
        Assert.AreEqual(attempt, latest.Result!.AttemptId);
        Assert.AreEqual("Verified", latest.Result.Status);
        Assert.AreEqual("Summary", latest.Result.Summary == "Result summary" ? "Summary" : "wrong");
        Assert.AreEqual(1, latest.Result.Cleanup!.Items.Count);
        Assert.AreEqual("q-123", latest.Result.Cleanup.Items[0].QuarantineId);
        Assert.AreEqual(1, store.Read(attempt).Result!.Facts.Count);
        Assert.AreEqual(1, store.ListRecent().Count);
        Assert.IsFalse(Directory.EnumerateFiles(area.Path, "*.tmp-*").Any());

        var second = Envelope(Guid.NewGuid(), start.AddMinutes(1), start.AddMinutes(1).AddSeconds(2), "Unverified", "Second");
        store.Save(second);
        Assert.AreEqual(second.AttemptId, store.ReadLatest().Result!.AttemptId);
        var recent = store.ListRecent();
        Assert.AreEqual(2, recent.Count);
        Assert.AreEqual(second.AttemptId, recent[0].AttemptId);
        Assert.IsFalse(Directory.EnumerateFiles(area.Path, "*.tmp-*").Any());
    }

    [TestMethod]
    public void Store_MalformedFutureSchemaAndMissingFieldsAreUnavailableNotCrash()
    {
        using var area = new TempDir();
        var store = new HostResultStore(area.Path);
        Assert.IsFalse(store.ReadLatest().Available);
        Directory.CreateDirectory(area.Path);
        var latest = Path.Combine(area.Path, "latest.json");
        File.WriteAllText(latest, "{ this is not json");
        var bad = store.ReadLatest();
        Assert.IsFalse(bad.Available);
        StringAssert.Contains(bad.UnavailableReason, "malformed");
        File.WriteAllText(latest, "{\"schemaVersion\":99}");
        var future = store.ReadLatest();
        Assert.IsFalse(future.Available);
        StringAssert.Contains(future.UnavailableReason, "newer schema");
        File.WriteAllText(latest, "{\"schemaVersion\":1,\"attemptId\":\"" + Guid.NewGuid() + "\"}");
        var missing = store.ReadLatest();
        Assert.IsFalse(missing.Available);
        StringAssert.Contains(missing.UnavailableReason, "missing required fields");
        var presenter = HostResultPresenter.Build(bad, Array.Empty<HostResultEnvelope>(), true, null, DateTimeOffset.UtcNow);
        StringAssert.Contains(presenter.Text, "DISPLAY ONLY");
        Assert.IsNull(store.ListRecent().FirstOrDefault());
    }

    [TestMethod]
    public void Presenter_DoesNotTreatPreviousResultAsCompletionOfNewRequest()
    {
        using var area = new TempDir();
        var store = new HostResultStore(area.Path);
        var now = new DateTimeOffset(2026, 12, 31, 1, 10, 0, TimeSpan.Zero);
        var old = Envelope(Guid.NewGuid(), now.AddMinutes(-5), now.AddMinutes(-4), "Verified", "Old action");
        store.Save(old);
        var requested = now.AddSeconds(-30);
        var waiting = HostResultPresenter.Build(store.ReadLatest(), store.ListRecent(), true, requested, now);
        Assert.IsFalse(waiting.HasNewResult);
        StringAssert.Contains(waiting.State, "Waiting for a new");
        StringAssert.Contains(waiting.Text, "previous result");

        var fresh = Envelope(Guid.NewGuid(), requested.AddSeconds(2), now, "Failed", "New action");
        store.Save(fresh);
        var completed = HostResultPresenter.Build(store.ReadLatest(), store.ListRecent(), true, requested, now);
        Assert.IsTrue(completed.HasNewResult);
        StringAssert.Contains(completed.State, "Failed");
        StringAssert.Contains(completed.Text, "New action");

        var oldLatest = new HostResultLoad(true, null, old);
        var lateRequest = old.FinishedAtUtc.AddSeconds(1);
        var timedOut = HostResultPresenter.Build(oldLatest, new[] { old }, true, lateRequest, lateRequest.AddMinutes(6));
        Assert.IsFalse(timedOut.HasNewResult);
        StringAssert.Contains(timedOut.State, "outcome is unknown");
    }

    [TestMethod]
    public void Projection_CarriesAttemptIdCleanupOutcomeAndQuarantineId()
    {
        var attempt = Guid.NewGuid();
        var quarantineId = Guid.NewGuid();
        var started = new DateTimeOffset(2026, 12, 31, 1, 20, 0, TimeSpan.Zero);
        var candidate = new CleanupCandidate("cache.tmp", "FileSystemJunk", CleanupKind.File, "Good",
            Array.Empty<CleanupEvidence>(), true, CleanupReviewState.DefaultSelected, "eligible", @"C:\Fixture\cache.tmp");
        var record = new QuarantineRecord(quarantineId, @"C:\Fixture\cache.tmp", @"C:\", @"Q:\backup\cache.tmp", 4, 1, new string('a', 64), "quarantined");
        var cleanup = new CleanupSessionResult(CleanupSessionStatus.Completed, "Cleanup summary",
            new[] { new CleanupItemResult(candidate, QuarantineOutcome.Quarantined, "Moved to backup", record) },
            new[] { "Cleanup note" }, new[] { candidate });
        var report = new HostReport
        {
            Kind = HostActionKind.Uninstall,
            Status = HostFinalStatus.Verified,
            Summary = "Verified summary",
            Facts = new[] { new HostFact("Application", "Fixture") },
            Notes = new[] { "Observation: verified" },
            CleanupEligible = true,
            Cleanup = cleanup
        };

        var envelope = HostResultProjection.Create(report, attempt, started, started.AddSeconds(7));

        Assert.AreEqual(HostResultEnvelope.CurrentSchemaVersion, envelope.SchemaVersion);
        Assert.AreEqual(attempt, envelope.AttemptId);
        Assert.AreEqual("Uninstall", envelope.ActionKind);
        Assert.AreEqual("Verified", envelope.Status);
        Assert.AreEqual(started, envelope.StartedAtUtc);
        Assert.AreEqual(1, envelope.Cleanup!.Items.Count);
        Assert.AreEqual("Quarantined", envelope.Cleanup.Items[0].Outcome);
        Assert.AreEqual(quarantineId.ToString("N"), envelope.Cleanup.Items[0].QuarantineId);
        Assert.AreEqual(CleanupKind.File.ToString(), envelope.Cleanup.Items[0].Kind);
        StringAssert.Contains(envelope.ProjectionNote, "Display-only");
    }

    private static HostResultEnvelope Envelope(Guid attempt, DateTimeOffset start, DateTimeOffset finish, string status, string summary) => new()
    {
        AttemptId = attempt,
        ActionKind = "Uninstall",
        Status = status,
        StartedAtUtc = start,
        FinishedAtUtc = finish,
        Summary = summary,
        Facts = new[] { new HostResultFact("Application", "Fixture") },
        Notes = new[] { "note" },
        Cleanup = new HostResultCleanup("Completed", "Cleanup summary",
            new[] { new HostResultCleanupItem("cache.tmp", "File", "Good", "Quarantined", "q-123", "Moved") },
            Array.Empty<string>())
    };

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bcu-result-tests", Guid.NewGuid().ToString("N"));
        public void Dispose()
        {
            try { if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
