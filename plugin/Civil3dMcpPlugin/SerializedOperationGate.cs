using System.Diagnostics;

namespace Civil3DMcpPlugin;

internal sealed record SerializedOperationStatus(
  int WaitingCount,
  bool IsActive,
  string? CurrentOperation,
  OperationProgressSnapshot? Progress,
  CommandContextDiagnosticSnapshot? LastCompletionDiagnostics
);

/// <summary>
/// Limits Civil API dispatch to one active operation. SemaphoreSlim does not
/// provide a strict FIFO guarantee, so callers must rely only on maxConcurrency=1.
/// </summary>
internal sealed class SerializedOperationGate
{
  private readonly SemaphoreSlim _semaphore = new(1, 1);
  private readonly object _sync = new();
  private int _waitingCount;
  private bool _isActive;
  private string? _currentOperation;
  private OperationProgress? _progress;
  private CommandContextDiagnosticSnapshot? _lastCompletionDiagnostics;

  public SerializedOperationStatus GetStatus()
  {
    lock (_sync)
    {
      return new SerializedOperationStatus(
        _waitingCount,
        _isActive,
        _currentOperation,
        _progress?.GetStatus(),
        _lastCompletionDiagnostics
      );
    }
  }

  public async Task<Lease> EnterAsync(
    string operation,
    CancellationToken cancellationToken,
    InternalBenchmarkMeasurement? benchmarkMeasurement = null)
  {
    var waitStartedAt = benchmarkMeasurement == null
      ? (long?)null
      : Stopwatch.GetTimestamp();

    lock (_sync) { _waitingCount++; }

    try
    {
      await WaitForTurnAsync(cancellationToken).ConfigureAwait(false);
    }
    catch
    {
      lock (_sync) { _waitingCount--; }
      throw;
    }

    var activated = false;
    try
    {
      var progress = new OperationProgress();
      lock (_sync)
      {
        _waitingCount--;
        _isActive = true;
        _currentOperation = operation;
        _progress = progress;
        activated = true;
      }

      if (waitStartedAt is long startedAt)
      {
        benchmarkMeasurement!.RecordCommandContextWait(
          Stopwatch.GetElapsedTime(startedAt)
        );
      }

      return new Lease(this, progress);
    }
    catch
    {
      if (activated)
      {
        lock (_sync)
        {
          _isActive = false;
          _currentOperation = null;
          _progress = null;
        }
      }
      _semaphore.Release();
      throw;
    }
  }

  /// <summary>
  /// Waits on the semaphore once, so that a caller keeps its place, and looks
  /// beside it whether the operation in front can still end by itself.
  /// </summary>
  private async Task WaitForTurnAsync(CancellationToken cancellationToken)
  {
    using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    var turn = _semaphore.WaitAsync(giveUp.Token);
    var watch = new QueueBlockWatch();
    while (!turn.IsCompleted)
    {
      await Task.WhenAny(turn, Task.Delay(QueueBlockWatch.LookInterval, giveUp.Token)).ConfigureAwait(false);
      if (turn.IsCompleted) break;
      OperationProgress? running;
      lock (_sync) { running = _progress; }
      if (watch.Look(running, running?.GetStatus(), Stopwatch.GetTimestamp()) is not { } reason) continue;

      giveUp.Cancel();
      try
      {
        await turn.ConfigureAwait(false);
        return; // The operation in front ended in the last moment.
      }
      catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
      {
        throw new JsonRpcDispatchException("CIVIL3D.COMMAND_CONTEXT_TIMEOUT", reason);
      }
    }
    await turn.ConfigureAwait(false);
  }

  private void Exit()
  {
    lock (_sync)
    {
      // Keep exactly one immutable, data-free receipt for fast control calls.
      // Retaining a receipt never changes admission or semaphore ownership.
      _lastCompletionDiagnostics = _progress?.GetStatus().CompletionDiagnostics;
      _isActive = false;
      _currentOperation = null;
      _progress = null;
    }
    _semaphore.Release();
  }

  internal sealed class Lease : IDisposable
  {
    private SerializedOperationGate? _owner;

    public Lease(SerializedOperationGate owner, OperationProgress progress)
    {
      _owner = owner;
      Progress = progress;
    }

    public OperationProgress Progress { get; }

    public void Dispose()
    {
      Interlocked.Exchange(ref _owner, null)?.Exit();
    }
  }
}
