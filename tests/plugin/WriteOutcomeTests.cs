using System.Text.Json.Nodes;
using Autodesk.AutoCAD.ApplicationServices;

namespace Civil3DMcpPlugin;

internal static partial class PluginCoreTests
{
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
