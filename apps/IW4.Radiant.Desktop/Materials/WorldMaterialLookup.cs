namespace IW4.Radiant.Desktop.Materials;

internal sealed class WorldMaterialLookup
{
    internal IReadOnlyDictionary<string, MaterialSource> Materials { get; }
    private readonly Dictionary<string, string[]> _candidates = new(StringComparer.Ordinal);

    private WorldMaterialLookup(IReadOnlyDictionary<string, MaterialSource> catalog, string? mapName,
        IReadOnlyDictionary<string, string>? choices)
    {
        var materials = new Dictionary<string, MaterialSource>(catalog, StringComparer.Ordinal);
        Materials = materials;
        var shared = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var scoped = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        string? prefix = string.IsNullOrEmpty(mapName) ? null : mapName + "/";
        foreach (var (name, source) in catalog)
        {
            if (source.SourceDirectory is null || source.Cod4SourcePath is not null) continue;
            bool local = prefix is not null && name.StartsWith(prefix, StringComparison.Ordinal);
            string qualified = local ? name[prefix!.Length..] : name;
            int separator = qualified.IndexOf('/');
            if (separator < 0) continue;
            // MaterialExchange stores generated world names such as *42n_34n
            // under generated/_42n_34n.json. Keep the physical catalog key.
            const string generated = "generated/_";
            if (qualified.StartsWith(generated, StringComparison.Ordinal) &&
                qualified.Length > generated.Length && char.IsAsciiDigit(qualified[generated.Length]) &&
                !qualified.AsSpan(generated.Length).Contains('/'))
                Add(local ? scoped : shared, "*" + qualified[generated.Length..], name);
            if (local && qualified[..separator] == "m") Add(scoped, qualified, name);
            if (qualified[..separator] is not ("w" or "wc")) continue;
            string shortName = qualified[(separator + 1)..];
            if (shortName.Length == 0) continue;
            if (local) Add(scoped, qualified, name);
            Add(local ? scoped : shared, shortName, name);
        }
        // An exact IW4 definition wins, including one with a reported source error.
        // Other maps can use the same short names, so only this map and shared assets qualify.
        foreach (string alias in scoped.Keys.Union(shared.Keys, StringComparer.Ordinal))
        {
            if (MaterialSource.IsStockTool(alias) || catalog.TryGetValue(alias, out var exact) &&
                exact.SourceDirectory is not null && exact.Cod4SourcePath is null) continue;
            var names = scoped.GetValueOrDefault(alias) ?? shared[alias];
            names.Sort(StringComparer.Ordinal);
            if (names.Count == 1) materials[alias] = catalog[names[0]];
            else
            {
                _candidates.Add(alias, names.ToArray());
                if (choices is not null && choices.TryGetValue(alias, out string? choice) && names.Contains(choice))
                    materials[alias] = catalog[choice];
                else
                    materials[alias] = new MaterialSource(alias, "", false, default)
                    {
                        PreviewDefinitionAvailable = false,
                        CatalogIssue = $"Choose a material variant for '{alias}': {string.Join(", ", names)}."
                    };
            }
        }
    }

    internal static WorldMaterialLookup Create(IReadOnlyDictionary<string, MaterialSource> catalog,
        string? mapName, IReadOnlyDictionary<string, string>? choices = null) => new(catalog, mapName, choices);

    internal IReadOnlyList<string> Candidates(string authoredName) =>
        _candidates.TryGetValue(authoredName, out var names) ? names : [];

    private static void Add(Dictionary<string, List<string>> aliases, string alias, string name)
    {
        if (!aliases.TryGetValue(alias, out var names)) aliases.Add(alias, names = []);
        names.Add(name);
    }
}
