using IW4.Render.Materials;

namespace IW4.Render.WebGpu.Maps;

internal static class MapPassChain
{
    internal static T[] Select<T>(IReadOnlyList<T> candidates,
        Func<T, MaterialPassIdentity> identity,
        Func<IReadOnlyList<T>, bool> ready)
    {
        if (candidates.Count == 1)
        {
            T only = candidates[0];
            return identity(only).TechniquePass.PassIndex == 0 && ready(candidates) ? [only] : [];
        }
        var groups = new Dictionary<(string Material, string TechniqueSet, int Slot, string Technique), List<T>>();
        var orderedGroups = new List<List<T>>();
        foreach (T candidate in candidates)
        {
            MaterialPassIdentity pass = identity(candidate);
            if (pass.TechniquePass.PassIndex < 0)
                continue;
            var key = (pass.MaterialName, pass.TechniquePass.TechniqueSetName,
                pass.TechniquePass.TechniqueSlot, pass.TechniquePass.TechniqueName);
            if (!groups.TryGetValue(key, out List<T>? group))
            {
                group = [];
                groups.Add(key, group);
                orderedGroups.Add(group);
            }
            group.Add(candidate);
        }

        foreach (List<T> group in orderedGroups)
        {
            var ordered = new List<T>();
            bool gap = false;
            foreach (T candidate in group.OrderBy(candidate => identity(candidate).TechniquePass.PassIndex))
            {
                int index = identity(candidate).TechniquePass.PassIndex;
                if (index == ordered.Count)
                    ordered.Add(candidate);
                else if (index > ordered.Count)
                {
                    gap = true;
                    break;
                }
            }
            if (!gap && ordered.Count != 0 && ready(ordered))
                return ordered.ToArray();
        }
        return [];
    }
}
