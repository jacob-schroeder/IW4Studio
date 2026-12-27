namespace IW4.Radiant.Desktop.MapSource.Recovery;

internal readonly record struct MapRecoveryEdge(
    int First, int FirstEdge, int Second, int SecondEdge, bool Forward, bool Invalid);
