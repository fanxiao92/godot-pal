using Xunit;

namespace Pal.Prepare.Tests;

public sealed class PrepareSchedulingTests
{
    [Fact]
    public void Shared_game_project_tests_use_one_named_collection()
    {
        Type[] sharedProjectTests =
        [
            typeof(AudioPrepareProcessTests),
            typeof(CampaignDataPrepareProcessTests),
            typeof(CutscenePrepareProcessTests),
            typeof(DialoguePrepareProcessTests),
            typeof(ExternalAssetPackTests),
            typeof(FireEffectsPrepareProcessTests),
            typeof(ItemBitmapsPrepareProcessTests),
            typeof(WorldPrepareProcessTests),
        ];

        // xUnit v2 exposes the collection name only as a public constructor argument.
        var names = sharedProjectTests.Select(type =>
        {
            var collection = Assert.Single(type.CustomAttributes, a => a.AttributeType == typeof(CollectionAttribute));
            return Assert.IsType<string>(Assert.Single(collection.ConstructorArguments).Value);
        });
        Assert.False(string.IsNullOrWhiteSpace(Assert.Single(names.Distinct(StringComparer.Ordinal))));
    }
}
