namespace KSATelemetryOverlay;

/// Counts failures of one stage in a row. Each stage needs its own: sharing one lets a stage
/// that works reset the count of a stage that never does.
public sealed class FailureGuard(int tolerance)
{
    public int Consecutive { get; private set; }

    /// Only the first failure of a run is worth logging; the rest repeat it every frame.
    public bool IsFirst => Consecutive == 1;

    public bool Exhausted => Consecutive >= tolerance;

    public void Succeeded() => Consecutive = 0;

    public void Failed() => Consecutive++;
}
