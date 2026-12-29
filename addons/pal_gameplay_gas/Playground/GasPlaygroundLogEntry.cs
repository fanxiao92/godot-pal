#nullable enable

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Immutable entry in the read-only operation log maintained by <see cref="GasPlaygroundSession"/>.
/// </summary>
public sealed record GasPlaygroundLogEntry(
    int SequenceNumber,
    int TotalGlobalSteps,
    GasPlaygroundLogKind Kind,
    bool IsSuccess,
    string Summary,
    GasFailureReason FailureReason = GasFailureReason.None,
    string? TargetUnitId = null);
