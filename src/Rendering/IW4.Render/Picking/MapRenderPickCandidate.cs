namespace IW4.Render.Picking;

public readonly record struct MapRenderPickCandidate(
    MapRenderPickHit Hit,
    MapRenderPickCandidateLayer Layer,
    int DistanceRank,
    int Priority,
    bool IsTextured,
    bool IsCameraColorCandidate,
    bool IsFallbackMaterialCandidate,
    bool HasColorSemantic,
    bool HasNonDegenerateUv,
    float UvArea,
    string Reason);
