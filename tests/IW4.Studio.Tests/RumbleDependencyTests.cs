using System.Text;
using IW4.Formats.SourceFormat.Weapon;
using Xunit;

namespace IW4.Studio.Tests;

public sealed class RumbleDependencyTests
{
    [Theory]
    [InlineData("steady_l", "steady_h")]
    [InlineData("heavygun_fire_l.rmb", "heavygun_fire_h.rmb")]
    public void Definition_preserves_both_graph_names_and_graphs_have_no_dependencies(string low, string high)
    {
        byte[] definition = Encoding.UTF8.GetBytes($@"RUMBLE\lowRumbleFile\{low}\highRumbleFile\{high}");
        var graphs = WeaponNativeExchange.EnumerateRumbleGraphFiles("rumble/fire", definition);

        Assert.Equal(new[] { $"rumble/{low}", $"rumble/{high}" }, graphs);
        foreach (string graph in graphs)
            Assert.Empty(WeaponNativeExchange.EnumerateRumbleGraphFiles(
                graph, "RUMBLEGRAPHFILE\r\n\r\n2\r\n0 1\r\n1 1\r\n"u8));
    }

    [Theory]
    [InlineData(@"RUMBLE\lowRumbleFile\../outside\highRumbleFile\steady_h")]
    [InlineData(@"RUMBLE\lowRumbleFile\steady_l\highRumbleFile\other.txt")]
    [InlineData(@"RUMBLE\lowRumbleFile\steady_l\lowRumbleFile\other\highRumbleFile\steady_h")]
    [InlineData(@"RUMBLE\lowRumbleFile\steady_l\duration\1")]
    [InlineData("RUMBLEGRAPHFILE_EXTRA\n2\n0 1\n1 1")]
    public void Invalid_rumble_input_is_rejected(string content)
    {
        Assert.Throws<InvalidDataException>(() => WeaponNativeExchange.EnumerateRumbleGraphFiles(
            "rumble/fire", Encoding.UTF8.GetBytes(content)));
    }
}
