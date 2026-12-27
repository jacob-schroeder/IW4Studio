using System.Numerics;

namespace IW4.Radiant.Desktop.MapSource.Recovery;

internal readonly record struct BrushHullPlane(Vector3 Normal, double Distance, string Material, bool HasNativeWinding = false);
