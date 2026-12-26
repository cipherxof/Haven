using Avalonia3DControl.Core.Models;
using Avalonia3DControl.Materials;
using Avalonia3DControl.Rendering;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Rendering;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Rendering;

/// <summary>What the graphics card holds for the models of a scene.</summary>
public sealed class SceneCacheTests
{
    [Fact]
    public void Models_that_left_the_scene_are_deleted_and_made_again_when_they_come_back()
    {
        var made = 0;
        var deleted = new List<int>();
        var cache = new SceneCache<Model3D, int>(_ => ++made, deleted.Add);
        var (house, lamp) = (new Model3D(), new Model3D());

        Assert.Equal(1, cache.Get(house));
        Assert.Equal(2, cache.Get(lamp));
        cache.Keep(new HashSet<Model3D> { house, lamp });
        Assert.Equal(1, cache.Get(house));
        Assert.Empty(deleted);

        cache.Keep(new HashSet<Model3D> { house });
        Assert.Equal([2], deleted);
        Assert.False(cache.TryGet(lamp, out _));
        Assert.Equal(3, cache.Get(lamp));
        cache.Clear();
        Assert.Equal([2, 1, 3], deleted);
    }

    [Fact]
    public void Copies_of_a_model_share_their_picture_and_keep_it_while_they_are_removed()
    {
        var host = new SceneHost();
        var picture = new Dictionary<uint, ResolvedTexture> { [0x77] = new(4, 4, 9, new byte[8]) };
        var placements = new[] { new PlacedModelReference(), new PlacedModelReference() };
        var batches = placements.Select(placement =>
        {
            var document = GameFixtures.Square(0x77);
            return new MdnSceneBatch(document, MdnSceneRenderer.BuildModels(document), picture, placement);
        }).ToArray();

        host.ReplaceModels(batches);

        var models = batches.SelectMany(batch => batch.Models).ToArray();
        Assert.Equal(2, models.Length);
        Assert.Single(models.Select(model => Assert.IsType<ModelTexture>(model.Texture)).Distinct());
        var removed = host.RemovePlacements(new HashSet<PlacedModelReference> { placements[0] });
        Assert.DoesNotContain(models[0], host.Scene.Models);
        host.RestorePlacements(removed);
        Assert.Contains(models[0], host.Scene.Models);
        Assert.Equal(models[1].Texture, models[0].Texture);
    }
}
