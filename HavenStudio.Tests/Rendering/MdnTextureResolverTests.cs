using HavenStudio.Extensions;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Mdn;
using HavenStudio.Formats.Txn;
using HavenStudio.Rendering;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;
using static HavenStudio.Tests.TestSupport.GameFixtures;

namespace HavenStudio.Tests.Rendering;

public sealed class MdnTextureResolverTests
{
    [Fact]
    public async Task A_texture_whose_list_has_a_wrong_size_gets_the_size_of_its_image()
    {
        // The data has 16 by 8 pixels, but the list says 8 by 8 beside the texture.
        var list = new TxnFile();
        var info = new TxnInfo(Hash("print"), Hash("shirt"), 8, 8, 0, 0, 0, 1, 1, 0, 0);
        list.Images.Add(new TxnImage(16, 8, 9, 1, 0, 0));
        list.ImageInfo.Add(info);
        list.IndexLookup[info] = 0;
        using var file = new MemoryStream();
        list.Save(file, Endianness.Big);
        var data = new DldFile();
        data.Textures.Add(new DldTexture(0x91, DldPriority.Main, Hash("shirt"), 64, 64, 1, 0, Enumerable.Range(0, 64).Select(value => (byte)value).ToArray()));
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteStage(temp, "n001a",
            ("shirt.txn", file.ToArray()),
            ("cache.dlz", TextureContainer.Build(data, WorkspacePath.Physical("/cache.dlz"), Endianness.Big))));
        var model = new Mdn { Bounds = new MdnBounds() };
        model.Textures.Add(new MdnTexture { NameHash = (int)Hash("print") });

        Assert.True(new MdnTextureResolver().TryResolveAll(model, stage, out var textures));

        var texture = textures[Hash("print")];
        Assert.Equal((16, 8), (texture.Width, texture.Height));
        Assert.Equal(data.Textures[0].Data, texture.Data);
    }
}
