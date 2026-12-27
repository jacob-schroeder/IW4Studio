namespace IW4.Radiant.Desktop.MapSource.Recovery;

internal readonly record struct MapTerrainQuad(
    int A, int B, int C, int D, int First, int Second, float Score)
{
    internal int Corner(int index) => (index % 4) switch
    {
        0 => A,
        1 => B,
        2 => C,
        _ => D
    };
}
