using HavenStudio.Extensions;

namespace HavenStudio.Tests.Services;

/// <summary>The games that can be chosen and their folders. Changes stay in memory.</summary>
public sealed class GameSettingsTests
{
    static GameSettingsTests() => SettingsStore.Current.IsTemporary = true;

    [Theory]
    [InlineData(GameType.MetalGearSolid4, Endianness.Big)]
    [InlineData(GameType.MetalGearOnline2, Endianness.Big)]
    [InlineData(GameType.MetalGearArcade, Endianness.Little)]
    public void Choosing_a_game_sets_the_byte_order_of_its_files(GameType game, Endianness byteOrder)
    {
        var settings = SettingsStore.Current;
        var before = settings.SelectedGame;
        try
        {
            settings.SelectedGame = game;

            Assert.Equal(byteOrder, EndianBinaryReader.DefaultEndianness);
            Assert.Equal(byteOrder, EndianBinaryWriter.DefaultEndianness);
        }
        finally
        {
            settings.SelectedGame = before;
        }
    }

    [Fact]
    public void Every_game_has_its_own_folder_and_the_selected_one_decides_which_is_used()
    {
        var settings = SettingsStore.Current;
        var before = settings.SelectedGame;
        GameType[] games = [GameType.MetalGearOnline2, GameType.MetalGearArcade];
        var folders = games.Select(settings.GetGameDirectory).ToArray();
        var changes = 0;
        settings.PropertyChanged += Count;
        try
        {
            settings.SelectedGame = GameType.MetalGearOnline2;
            settings.SetGameDirectory(GameType.MetalGearOnline2, "/games/online");
            changes = 0;

            // The folder of another game changes nothing about the selected one.
            settings.SetGameDirectory(GameType.MetalGearArcade, "/games/arcade");
            Assert.Equal(0, changes);
            Assert.Equal("/games/online", settings.GameDirectory);

            // Choosing the other game brings its folder, which the game library listens for.
            settings.SelectedGame = GameType.MetalGearArcade;
            Assert.Equal(1, changes);
            Assert.Equal("/games/arcade", settings.GameDirectory);
        }
        finally
        {
            settings.PropertyChanged -= Count;
            for (var index = 0; index < games.Length; index++)
            {
                settings.SetGameDirectory(games[index], folders[index]);
            }
            settings.SelectedGame = before;
        }

        void Count(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SettingsStore.GameDirectory))
            {
                changes++;
            }
        }
    }

    [Fact]
    public void The_games_that_are_saved_keep_their_numbers() => Assert.Equal(
        [0, 1, 2, 3],
        new[]
        {
            GameType.MetalGearSolid4, GameType.MetalGearArcade, GameType.MetalGearSolid3GcxOnly,
            GameType.MetalGearOnline2
        }.Select(game => (int)game));
}
