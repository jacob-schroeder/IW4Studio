namespace IW4.Render.WebGpu.Maps;

internal sealed record MapPipelineArchive(string[] Shaders, MapPipelineRecipe[] Pipelines)
{
    internal static MapPipelineArchive Capture(HashSet<MapPipelineSource> used)
    {
        var shaders = new List<string>();
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        int ShaderId(string? source)
        {
            if (source is null) return -1;
            if (ids.TryGetValue(source, out int id)) return id;
            id = shaders.Count;
            ids.Add(source, id);
            shaders.Add(source);
            return id;
        }

        var recipes = new MapPipelineRecipe[used.Count];
        int index = 0;
        foreach (var program in used)
            recipes[index++] = new MapPipelineRecipe(ShaderId(program.Vertex), ShaderId(program.Fragment),
                program.InputCount, program.CloudFrames, program.State);
        return new MapPipelineArchive(shaders.ToArray(), recipes);
    }

    internal MapPipelineSource Source(int index)
    {
        var recipe = Pipelines[index];
        return new MapPipelineSource(Shaders[recipe.Vertex], recipe.Fragment < 0 ? null : Shaders[recipe.Fragment],
            recipe.InputCount, recipe.CloudFrames, recipe.State);
    }

    internal bool IsValid()
    {
        if (Shaders is not { Length: > 0 } || Pipelines is not { Length: > 0 })
            return false;
        foreach (string shader in Shaders)
        {
            if (string.IsNullOrEmpty(shader) || shader.Contains('\0'))
                return false;
        }

        foreach (var pipeline in Pipelines)
        {
            if ((uint)pipeline.Vertex >= Shaders.Length ||
                pipeline.Fragment < -1 || pipeline.Fragment >= Shaders.Length ||
                pipeline.CloudFrames is not (0 or 1 or 3) ||
                pipeline.InputCount <= 0 || pipeline.InputCount > 16 - 4 * Math.Max(1, pipeline.CloudFrames))
                return false;
        }
        return true;
    }
}
