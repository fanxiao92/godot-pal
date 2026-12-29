namespace Pal.Gameplay.GAS;

internal static class GasBatchCoordinator
{
    internal static IDisposable BeginCombinedBatch(
        GameplayTagSet tags,
        AttributeSet attributes,
        IGasDispatchCoordinator? sharedDispatchCoordinator)
    {
        if (sharedDispatchCoordinator is not null)
        {
            tags.EnterExternalBatch();
            attributes.EnterExternalBatch();
            return new GasBatchScope(() => ExitCombinedExternalBatch(tags, attributes, sharedDispatchCoordinator));
        }

        var tagBatch = tags.BeginBatch();
        var attributeBatch = attributes.BeginBatch();
        return new GasBatchScope(() =>
        {
            attributeBatch.Dispose();
            tagBatch.Dispose();
        });
    }

    internal static void ExitCombinedExternalBatch(
        GameplayTagSet tags,
        AttributeSet attributes,
        IGasDispatchCoordinator sharedDispatchCoordinator)
    {
        var items = new List<GasDispatchItem>();
        tags.ExitExternalBatch(items);
        attributes.ExitExternalBatch(items);
        if (items.Count > 0)
        {
            sharedDispatchCoordinator.EnqueueAndDrain(items);
        }
    }
}
