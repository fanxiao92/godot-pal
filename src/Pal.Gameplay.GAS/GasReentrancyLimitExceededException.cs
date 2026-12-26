using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Deterministic diagnostic exception thrown when re-entrant GAS change notifications
/// exceed the bounded dispatch round limit instead of overflowing the call stack.
/// </summary>
public sealed class GasReentrancyLimitExceededException : InvalidOperationException
{
    public const int DefaultMaxRounds = 64;

    public GasReentrancyLimitExceededException(
        int maxRounds,
        IEnumerable<string>? involvedTargets = null,
        string? message = null)
        : this(ValidateMaxRounds(maxRounds), CopyAndValidateTargets(involvedTargets), message)
    {
    }

    private GasReentrancyLimitExceededException(int maxRounds, string[] targets, string? message)
        : base(BuildMessage(maxRounds, targets, message))
    {
        MaxRounds = maxRounds;
        InvolvedTargets = targets.Length == 0
            ? ReadOnlyCollection<string>.Empty
            : Array.AsReadOnly(targets);
    }

    public int MaxRounds { get; }

    public IReadOnlyList<string> InvolvedTargets { get; }

    private static int ValidateMaxRounds(int maxRounds)
    {
        if (maxRounds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRounds), maxRounds, "Maximum reentrancy rounds must be greater than zero.");
        }

        return maxRounds;
    }

    private static string[] CopyAndValidateTargets(IEnumerable<string>? involvedTargets)
    {
        if (involvedTargets is null)
        {
            return [];
        }

        var list = new List<string>();
        var index = 0;
        foreach (var target in involvedTargets)
        {
            if (string.IsNullOrWhiteSpace(target))
            {
                throw new ArgumentException($"Involved target at index {index} cannot be null or whitespace.", nameof(involvedTargets));
            }

            list.Add(target);
            index++;
        }

        return list.Count == 0 ? [] : list.ToArray();
    }

    private static string BuildMessage(int maxRounds, string[] targets, string? customMessage)
    {
        if (!string.IsNullOrWhiteSpace(customMessage))
        {
            return customMessage;
        }

        return targets.Length == 0
            ? $"GAS notification reentrancy limit ({maxRounds} rounds) exceeded."
            : $"GAS notification reentrancy limit ({maxRounds} rounds) exceeded. Involved targets: {string.Join(", ", targets)}.";
    }
}
