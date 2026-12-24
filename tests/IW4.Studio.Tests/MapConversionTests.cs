using IW4.Game.Assets.Material;
using IW4.Game.Assets.XModel;
using MapConverter.CommandLine;
using MapConverter.Game.IW3.PS3.Conversion;
using MapConverter.Game.IW3.Rules;
using Xunit;

namespace IW4.Studio.Tests;

public sealed class MapConversionTests
{
    private static readonly string BootstrapDirectory = Path.Combine(AppContext.BaseDirectory, "bootstrap", "ps3");

    [Theory]
    [InlineData("pc", "US/Russia", SourcePlatform.Pc, FactionProfile.UsRussia)]
    [InlineData("ps3", "tf141/opfor", SourcePlatform.Ps3, FactionProfile.Tf141Opfor)]
    public void Full_conversion_routes_the_platform_and_faction_profile(
        string platform, string factions, SourcePlatform expectedPlatform, FactionProfile expectedFactions)
    {
        var result = CommandLineParser.Parse(["--game", "iw3", "--platform", platform, "--map", "map.ff",
            "--load", "load.ff", "--source-fastfiles", "stock", "--imagefile-index", "-1",
            "--factions", factions, "--output", "out"]);

        var options = Assert.IsType<MapConverterOptions>(result.Options);
        Assert.Equal(SourceGame.Iw3, options.Game);
        Assert.Equal(expectedPlatform, options.Platform);
        Assert.Equal(expectedFactions, options.Factions);
        Assert.Equal(-1, options.ImageFileIndex);
    }

    [Fact]
    public void World_only_conversion_rejects_faction_selection()
    {
        var result = CommandLineParser.Parse(["--game", "iw3", "--platform", "pc", "--map", "map.ff",
            "--world-template", "template.ff", "--factions", "us/russia", "--output", "out"]);

        Assert.Null(result.Options);
        Assert.Equal("Option '--factions' requires full conversion.", result.ErrorMessage);
    }

    [Theory]
    [InlineData(FactionProfile.UsRussia, "mp_body_army_sniper", "rangers", "ussr")]
    [InlineData(FactionProfile.Tf141Opfor, "viewhands_tf141", "taskforce141", "arab")]
    public void Faction_assets_include_the_selected_team_models_and_ordered_icons(
        FactionProfile factions, string model, string allies, string axis)
    {
        var (materials, models) = Iw3Ps3MapConverter.LoadFactionAssets(
            BootstrapDirectory, factions, CancellationToken.None);

        Assert.Contains(models.Assets.OfType<XModelAsset>(), asset => asset.Name == model);
        var icons = materials.Assets.OfType<MaterialAsset>()
            .Select(asset => asset.SerializedAssetName)
            .Where(name => name?.StartsWith("faction_128_", StringComparison.Ordinal) == true);
        Assert.Equal([$"faction_128_{allies}", $"faction_128_{allies}_fade",
            $"faction_128_{axis}", $"faction_128_{axis}_fade"], icons);
    }

    [Fact]
    public void Cancellation_precedes_loading_the_first_faction_model()
    {
        var token = new CancellationToken(canceled: true);
        var error = Assert.Throws<OperationCanceledException>(() =>
            Iw3Ps3MapConverter.LoadFactionAssets(BootstrapDirectory, FactionProfile.UsRussia, token));
        Assert.Equal(token, error.CancellationToken);
    }
}
