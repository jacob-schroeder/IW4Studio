namespace MapConverter.Game.IW4.PC.Rules

open System.Collections.Generic
open System.IO
open System.Numerics
open IW4.Game.Assets
open IW4.Game.Assets.Material
open IW4.Game.Assets.XModel
open IW4.Game.Codecs.XModel

module internal Iw4PcModelRules =
    // The PPU traces the collision LOD, but visits LOD 0 for impact marks
    // whenever the model has a collision LOD. Both need CPU-readable geometry.
    let CpuLods(model: string, lodCount: byte, collLod: byte) =
        if collLod = 255uy || lodCount = 0uy then Array.empty
        elif collLod >= lodCount || lodCount > 4uy then
            raise (InvalidDataException $"Invalid collision LOD {collLod} for '{model}'.")
        elif collLod = 0uy then [| 0 |]
        else [| 0; int collLod |]

    let CpuSurface(lod, surface: XSurface, buildTree: System.Func<XRigidVertList, XSurfaceCollisionTree>) =
        let flags = surface.StreamFlags ||| XSurfaceStreamFlags.Verts0InLarge ||| XSurfaceStreamFlags.TriIndicesInLarge
        let rigid =
            if lod <> 0 || surface.Deformed then surface.VertList
            else
                // The rigid mark visitor dereferences each tree without a null check.
                surface.VertList
                |> Seq.map (fun row ->
                    if not (isNull row.CollisionTree) then row
                    else XRigidVertList(BoneOffset = row.BoneOffset, VertCount = row.VertCount,
                                        TriOffset = row.TriOffset, TriCount = row.TriCount,
                                        CollisionTree = buildTree.Invoke(row)))
                |> Seq.toArray
                :> IReadOnlyList<XRigidVertList>
        XSurface(TileMode = surface.TileMode, DeformedRaw = surface.DeformedRaw, StreamFlags = flags,
                 VertCount = surface.VertCount, TriCount = surface.TriCount, TriIndices = surface.TriIndices,
                 Verts0 = surface.Verts0, Verts1 = surface.Verts1, VertexInfo = surface.VertexInfo,
                 PartBits = surface.PartBits, VertList = rigid, VertListCount = rigid.Count)

    // A branch can span several disconnected index ranges at UV seams.
    // Group by position, then keep the larger branch in each pair at similar
    // heights so the small cards at the top survive distance reduction.
    let private distantBranches (surface: XSurface) =
        let points = Array.init (int surface.VertCount) (fun i ->
            match XSurfaceVertexCodec.TryReadPosition(surface.Verts0, i) with
            | true, point -> point
            | _ -> raise (InvalidDataException "Invalid pine vertex position."))
        let parent = Array.init points.Length id
        let rec root i =
            if parent[i] <> i then parent[i] <- root parent[i]
            parent[i]
        let byPosition = Dictionary<Vector3, int>()
        for i = 0 to points.Length - 1 do
            if not (byPosition.TryAdd(points[i], i)) then parent[i] <- byPosition[points[i]]
        let vertex tri corner = int surface.TriIndices[tri * 3 + corner]
        let triangles = Array.init (int surface.TriCount) id
        for tri in triangles do
            let a = root (vertex tri 0)
            parent[root (vertex tri 1)] <- a
            parent[root (vertex tri 2)] <- a
        let height tri = (points[vertex tri 0].Z + points[vertex tri 1].Z + points[vertex tri 2].Z) / 3.0f
        let area tri =
            let a, b, c = points[vertex tri 0], points[vertex tri 1], points[vertex tri 2]
            Vector3.Cross(b - a, c - a).Length()
        triangles
        |> Array.groupBy (fun tri -> root (vertex tri 0))
        |> Array.map snd
        |> Array.sortBy (Array.averageBy height)
        |> Array.chunkBySize 2
        |> Array.collect (Array.maxBy (Array.sumBy area))
        |> Array.sort

    // Preserve source vertex order. The blend stream is grouped by influence
    // count and each group has a different number of words per vertex.
    let private compact (surface: XSurface) (triangles: int[]) =
        let indices = Array.init (3 * triangles.Length) (fun i ->
            int surface.TriIndices[3 * triangles[i / 3] + i % 3])
        let vertices = indices |> Array.distinct |> Array.sort
        let remap = Array.create (int surface.VertCount) -1
        vertices |> Array.iteri (fun i v -> remap[v] <- i)
        let stream (source: IReadOnlyList<byte>) =
            let stride = XSurfaceVertexCodec.StreamStride
            Array.init (vertices.Length * stride) (fun i -> source[vertices[i / stride] * stride + i % stride])
        let info = surface.VertexInfo
        let counts = [| info.Blend0; info.Blend1; info.Blend2; info.Blend3 |]
        let weights = ResizeArray<uint16>()
        let mutable vertex, word = 0, 0
        for bucket = 0 to counts.Length - 1 do
            let width = 2 * bucket + 1
            let stop = vertex + int counts[bucket]
            counts[bucket] <- 0us
            while vertex < stop do
                if remap[vertex] >= 0 then
                    counts[bucket] <- counts[bucket] + 1us
                    for i = word to word + width - 1 do weights.Add info.VertsBlend[i]
                word <- word + width
                vertex <- vertex + 1
        let verts, tris = uint16 vertices.Length, uint16 triangles.Length
        let rigid =
            match surface.VertListCount with
            | 0 when vertex = int surface.VertCount -> Array.empty
            | 1 when vertex = 0 ->
                [| XRigidVertList(BoneOffset = surface.VertList[0].BoneOffset, VertCount = verts, TriCount = tris) |]
            | _ -> raise (InvalidDataException "Unexpected pine skinning layout.")
        XSurface(
            TileMode = surface.TileMode, DeformedRaw = surface.DeformedRaw, StreamFlags = surface.StreamFlags,
            VertCount = verts, TriCount = tris, TriIndices = (indices |> Array.map (fun i -> uint16 remap[i])),
            Verts0 = stream surface.Verts0, Verts1 = stream surface.Verts1, PartBits = surface.PartBits,
            VertList = rigid, VertListCount = rigid.Length,
            VertexInfo = XSurfaceVertexInfo(Blend0 = counts[0], Blend1 = counts[1], Blend2 = counts[2],
                                            Blend3 = counts[3], VertsBlend = weights.ToArray()))

    let AddPineLod(zone, model, lodCount: byte, materials: MaterialAsset[], lods: XModelLodInfo[],
                   definitions: ResizeArray<BaseAsset>) =
        let distance, expected =
            match zone, model with
            | "mp_xmas_rust", "foliage_xmas_tree" -> 1600.0f, 4
            | "mp_xmas_rust", "hjk_tree_pine_lg" -> 1800.0f, 3
            | "mp_xmas_rust", "hjk_tree_pine_sm" -> 1550.0f, 5
            | _ -> 0.0f, 0
        if expected = 0 || lodCount <> 1uy then struct (lodCount, materials)
        else
            let near = lods[0]
            let mesh = near.ModelSurfs
            if isNull mesh || mesh.Surfaces.Count <> expected || int near.NumSurfs <> expected ||
               materials.Length <> expected || near.SurfIndex <> 0us || near.Dist <= distance then
                raise (InvalidDataException($"Unexpected pine LOD layout for '{model}'."))
            let surfaces = Seq.toArray mesh.Surfaces
            let branches = distantBranches surfaces[1]
            surfaces[1] <- compact surfaces[1] branches
            match model with
            | "foliage_xmas_tree" ->
                // The lights overlay follows the same triangle order as the needles.
                if mesh.Surfaces[1].TriCount <> surfaces[3].TriCount then
                    raise (InvalidDataException "Mismatched Christmas tree layers.")
                surfaces[3] <- compact surfaces[3] branches
            | "hjk_tree_pine_sm" ->
                for i in [2; 3] do surfaces[i] <- compact surfaces[i] (distantBranches surfaces[i])
            | _ -> ()
            let far = XModelSurfsAsset(Name = model + "_ps3_far", NumSurfs = near.NumSurfs,
                                       PartBits = mesh.PartBits, Surfaces = surfaces)
            definitions.Add far
            lods[0] <- XModelLodInfo(Dist = distance, NumSurfs = near.NumSurfs,
                                     ModelSurfs = mesh, PartBits = near.PartBits)
            lods[1] <- XModelLodInfo(Dist = near.Dist, SurfIndex = near.NumSurfs, NumSurfs = near.NumSurfs,
                                     ModelSurfs = far, PartBits = near.PartBits)
            struct (2uy, Array.append materials materials)
