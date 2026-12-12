using System.Text.Json.Nodes;
using Autodesk.AutoCAD.ApplicationServices;

namespace Civil3DMcpPlugin;

internal static partial class PluginCoreTests
{
  private static async Task RejectWriteAsync()
  {
    foreach (var preview in new[] { false, true })
    {
      ResetEnvironment();
      ClearSafetyFiles();
      var request = JsonNode.Parse(CreateIdempotentWriteRequest(
        "reject", "refused-key", "example", saveDrawing: true))!;
      request["params"]!["preview"] = preview;
      var detailReads = 0;
      IEnumerable<int> ReadDetails()
      {
        Assert(CurrentDatabase.TransactionManager.ActiveCount == 1, "read rejection details in the transaction");
        detailReads++;
        yield return 7;
      }

      RoslynExecutor.Handler = (_, context) =>
      {
        context.ActivateDrawingAfterCall(Path.Combine(Plans, "Other.dwg"));
        return Task.FromResult<object?>(context.RejectWrite("No such corridor.",
          new { handle = "BAD", candidates = ReadDetails() }));
      };
      var failed = await SendAsync(request.ToJsonString());
      AssertError(failed, "CIVIL3D.WRITE_REJECTED");
      var response = JsonNode.Parse(failed)!;
      var error = response["error"]!;
      var receipt = response["receipt"]!;
      Assert(error["message"]!.GetValue<string>() == "No such corridor."
        && error["data"]!["handle"]!.GetValue<string>() == "BAD"
        && error["data"]!["candidates"]![0]!.GetValue<int>() == 7
        && detailReads == 1, "bounded diagnostics accompany the rejection");
      Assert(receipt["committed"]!.GetValue<bool>() == false && receipt["saved"]!.GetValue<bool>() == false
        && receipt["preview"]!.GetValue<bool>() == preview && receipt["changes"]!["rolledBack"]!.GetValue<bool>(),
        "rejection carries the actual transaction state");
      Assert(CurrentDatabase.TransactionManager.CommittedCount == 0 && CurrentDatabase.SaveAsCallCount == 0
        && DrawingSwitch.CallCount == 0 && DrawingChangeTracker.FailedCount == 1,
        "a refusal never reaches commit, switch or save");
      var journal = ReadJournalLines().Single();
      var entry = JsonNode.Parse(journal)!;
      Assert(!entry["ok"]!.GetValue<bool>() && entry["errorCode"]!.GetValue<string>() == "CIVIL3D.WRITE_REJECTED"
        && !journal.Contains("candidates") && !journal.Contains("No such corridor."), "journal records no script data");

      // Reusing the key with a different body would conflict if the refusal used it up.
      // An arbitrary script owns the meaning of its fields, even one named success.
      RoslynExecutor.Handler = (_, _) => Task.FromResult<object?>(new { success = false, error = "measurement" });
      var ordinary = JsonNode.Parse(await SendAsync(CreateIdempotentWriteRequest("plain", "refused-key", "other")))!;
      Assert(ordinary["result"]!["success"]!.GetValue<bool>() == false
        && ordinary["receipt"]!["committed"]!.GetValue<bool>() && CurrentDatabase.TransactionManager.CommittedCount == 1,
        "a plain return value is not a rejection marker");
    }
  }

  private static async Task PostCommitFailureKeepsKeyAsync()
  {
    foreach (var save in new[] { false, true })
    {
      ResetEnvironment();
      var request = CreateIdempotentWriteRequest("host-completion", "post-commit", "body", save);
      Application.DocumentManager.CommandContextCompletionException = new InvalidOperationException("host completion failed");
      var result = JsonNode.Parse(await SendAsync(request))!;
      Application.DocumentManager.CommandContextCompletionException = null;
      Assert(result["error"] != null && result["receipt"]!["committed"]!.GetValue<bool>()
        && result["receipt"]!["saved"]!.GetValue<bool>() == save,
        "the host fault must not hide a successful commit or save");
      AssertError(await SendAsync(request), "CIVIL3D.IDEMPOTENCY_COMPLETED");
      Assert(CurrentDatabase.TransactionManager.CommittedCount == 1
        && CurrentDatabase.SaveAsCallCount == (save ? 1 : 0) && RoslynExecutor.CallCount == 1,
        "no repeat after a failed command completion");
    }
  }

  private static async Task UncertainCommitKeepsKeyAsync()
  {
    ResetEnvironment();
    ClearSafetyFiles();
    var request = CreateIdempotentWriteRequest("uncertain", "uncertain-commit", "body", saveDrawing: true);
    CurrentDatabase.TransactionManager.CommitException = new InvalidOperationException("commit broke off");
    var answer = await SendAsync(request);
    AssertError(answer, "CIVIL3D.COMMIT_UNCERTAIN");
    var receipt = JsonNode.Parse(answer)!["receipt"]!.AsObject();
    Assert(receipt.ContainsKey("committed") && receipt["committed"] == null
      && receipt["commitUncertain"]!.GetValue<bool>() && receipt["changes"]!["rolledBack"] == null,
      "a failed commit cannot prove rollback");
    var line = JsonNode.Parse(ReadJournalLines().Single())!.AsObject();
    Assert(line.ContainsKey("committed") && line["committed"] == null
      && line["errorCode"]!.GetValue<string>() == "CIVIL3D.COMMIT_UNCERTAIN", "journal preserves uncertainty");
    CurrentDatabase.TransactionManager.CommitException = null;
    AssertError(await SendAsync(request), "CIVIL3D.IDEMPOTENCY_UNCERTAIN");
    AssertError(await SendAsync(CreateIdempotentWriteRequest("other", "uncertain-commit", "different")),
      "CIVIL3D.IDEMPOTENCY_CONFLICT");
    Assert(CurrentDatabase.TransactionManager.StartedCount == 1 && CurrentDatabase.SaveAsCallCount == 0,
      "no repeat or automatic save after an uncertain commit");
  }
}
