using System.Collections.ObjectModel;

namespace Pal.Gameplay.Interaction;

/// <summary>
/// Immutable static specification describing an interactable object, its declared static options,
/// and an optional default option identifier.
/// </summary>
public sealed class InteractableSpec
{
    /// <summary>
    /// Initializes a new <see cref="InteractableSpec"/> instance.
    /// </summary>
    /// <param name="interactableId">Unique identifier of the interactable object.</param>
    /// <param name="options">
    /// Optional declared static options. Any <see langword="null"/> elements are preserved verbatim
    /// so <see cref="InteractableSpecValidator"/> can report offline
    /// <see cref="InteractableSpecValidationCodes.NullOption"/> diagnostics rather than failing fast
    /// during deserialization or authoring construction.
    /// </param>
    /// <param name="defaultOptionId">Optional preferred default option identifier.</param>
    public InteractableSpec(
        InteractableId interactableId,
        IEnumerable<InteractionOptionSpec?>? options = null,
        InteractionOptionId? defaultOptionId = null)
    {
        InteractableId = interactableId;
        DefaultOptionId = defaultOptionId;

        if (options is null)
        {
            Options = ReadOnlyCollection<InteractionOptionSpec>.Empty;
        }
        else
        {
            var list = new List<InteractionOptionSpec>();
            foreach (var option in options)
            {
                list.Add(option!);
            }

            Options = list.Count == 0
                ? ReadOnlyCollection<InteractionOptionSpec>.Empty
                : Array.AsReadOnly(list.ToArray());
        }
    }

    public InteractableId InteractableId { get; }

    /// <summary>
    /// Gets the declared static options. Callers working with unvalidated specs must validate with
    /// <see cref="InteractableSpecValidator.Validate(InteractableSpec)"/> before assuming every
    /// element is non-null; specs accepted by <see cref="InteractionSystem.RegisterInteractable"/>
    /// are guaranteed to contain only validated non-null entries.
    /// </summary>
    public IReadOnlyList<InteractionOptionSpec> Options { get; }

    public InteractionOptionId? DefaultOptionId { get; }
}
