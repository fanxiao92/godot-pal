using System.Collections.ObjectModel;

namespace Pal.Gameplay.Interaction;

/// <summary>
/// Immutable static specification describing an interactable object, its declared static options,
/// and an optional default option identifier.
/// </summary>
public sealed class InteractableSpec
{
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

    public IReadOnlyList<InteractionOptionSpec> Options { get; }

    public InteractionOptionId? DefaultOptionId { get; }
}