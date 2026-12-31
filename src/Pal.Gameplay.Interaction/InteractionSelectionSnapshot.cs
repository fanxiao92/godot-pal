using System.Collections.ObjectModel;

namespace Pal.Gameplay.Interaction;

/// <summary>
/// Immutable value-equatable focus snapshot for a single <c>(InteractorId, InteractionSource)</c> channel.
/// </summary>
public sealed class InteractionSelectionSnapshot : IEquatable<InteractionSelectionSnapshot>
{
    public InteractionSelectionSnapshot(
        InteractorId interactorId,
        InteractionSource source,
        IEnumerable<InteractionCandidate>? candidates,
        IEnumerable<InteractionOption>? availableOptions,
        InteractionOption? defaultOption)
    {
        InteractionEnumGuards.ThrowIfInvalidSource(source);

        InteractorId = interactorId;
        Source = source;

        var candidateArray = CopyArray(candidates);
        Candidates = candidateArray.Length == 0
            ? ReadOnlyCollection<InteractionCandidate>.Empty
            : Array.AsReadOnly(candidateArray);

        FocusedCandidate = candidateArray.Length > 0 ? candidateArray[0] : null;

        var optionArray = CopyArray(availableOptions);
        AvailableOptions = optionArray.Length == 0
            ? ReadOnlyCollection<InteractionOption>.Empty
            : Array.AsReadOnly(optionArray);

        DefaultOption = defaultOption;
    }

    internal InteractionSelectionSnapshot(
        InteractorId interactorId,
        InteractionSource source,
        IReadOnlyList<InteractionCandidate> candidates,
        IReadOnlyList<InteractionOption> availableOptions,
        InteractionOption? defaultOption)
    {
        InteractorId = interactorId;
        Source = source;
        Candidates = candidates;
        FocusedCandidate = candidates.Count > 0 ? candidates[0] : null;
        AvailableOptions = availableOptions;
        DefaultOption = defaultOption;
    }

    public InteractorId InteractorId { get; }

    public InteractionSource Source { get; }

    public IReadOnlyList<InteractionCandidate> Candidates { get; }

    public InteractionCandidate? FocusedCandidate { get; }

    public InteractableId? FocusedInteractableId => FocusedCandidate?.InteractableId;

    public bool HasFocus => FocusedCandidate.HasValue;

    public IReadOnlyList<InteractionOption> AvailableOptions { get; }

    public InteractionOption? DefaultOption { get; }

    public static InteractionSelectionSnapshot Empty(InteractorId interactorId, InteractionSource source)
    {
        InteractionEnumGuards.ThrowIfInvalidSource(source);
        return new InteractionSelectionSnapshot(
            interactorId,
            source,
            ReadOnlyCollection<InteractionCandidate>.Empty,
            ReadOnlyCollection<InteractionOption>.Empty,
            defaultOption: null);
    }

    public bool Equals(InteractionSelectionSnapshot? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null)
        {
            return false;
        }

        if (InteractorId != other.InteractorId
            || Source != other.Source
            || FocusedCandidate != other.FocusedCandidate
            || DefaultOption != other.DefaultOption
            || Candidates.Count != other.Candidates.Count
            || AvailableOptions.Count != other.AvailableOptions.Count)
        {
            return false;
        }

        for (var i = 0; i < Candidates.Count; i++)
        {
            if (Candidates[i] != other.Candidates[i])
            {
                return false;
            }
        }

        for (var i = 0; i < AvailableOptions.Count; i++)
        {
            if (AvailableOptions[i] != other.AvailableOptions[i])
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj)
        => obj is InteractionSelectionSnapshot other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(InteractorId);
        hash.Add(Source);
        hash.Add(FocusedCandidate);
        hash.Add(DefaultOption);

        for (var i = 0; i < Candidates.Count; i++)
        {
            hash.Add(Candidates[i]);
        }

        for (var i = 0; i < AvailableOptions.Count; i++)
        {
            hash.Add(AvailableOptions[i]);
        }

        return hash.ToHashCode();
    }

    public static bool operator ==(InteractionSelectionSnapshot? left, InteractionSelectionSnapshot? right)
        => Equals(left, right);

    public static bool operator !=(InteractionSelectionSnapshot? left, InteractionSelectionSnapshot? right)
        => !Equals(left, right);

    private static T[] CopyArray<T>(IEnumerable<T>? source)
    {
        if (source is null)
        {
            return [];
        }

        var list = new List<T>();
        foreach (var item in source)
        {
            list.Add(item);
        }

        return list.Count == 0 ? [] : list.ToArray();
    }
}