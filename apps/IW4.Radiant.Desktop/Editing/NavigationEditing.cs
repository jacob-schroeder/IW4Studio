using System.Numerics;
using System.Text;
using IW4.Radiant.Desktop.MapSource;

namespace IW4.Radiant.Desktop.Editing;

internal static class NavigationEditing
{
    private const string IdKey = "nav_id";
    private const string LayerKey = "nav_layer";
    private const string LinksKey = "nav_links";
    internal static readonly string[] LinkTypes = ["walk", "stairs", "jump", "mantle", "ladder", "crouch", "prone", "drop", "balance", "blocked"];

    internal sealed record Link(string Target, string Type, bool OneWay)
    {
        public override string ToString() => $"{Target} - {Type}" + (OneWay ? " - one way" : "");
    }

    internal static bool IsNode(MapEntity entity) => entity.ClassName == "script_origin" && entity.Properties.ContainsKey(IdKey);

    internal static MapEntity Place(EditorSession session, Vector3 position)
    {
        string id = "nav_1";
        for (int number = 1; session.Document.Entities.Any(entity => IsNode(entity) && entity.Properties[IdKey] == id); number++)
            id = $"nav_{number + 1}";
        var node = new MapEntity();
        node.Properties["classname"] = "script_origin";
        node.Properties["origin"] = FormattableString.Invariant($"{position.X:G9} {position.Y:G9} {position.Z:G9}");
        node.Properties[IdKey] = id;
        session.Edit(() => { session.Document.Entities.Add(node); session.Selection.Set(node); });
        return node;
    }

    internal static void SetNode(EditorSession session, MapEntity node, string id, string layer)
    {
        if (!IsNode(node)) throw new ArgumentException("Select a navigation point.");
        id = id.Trim();
        layer = layer.Trim();
        ValidateId(id);
        ValidateId(layer);
        if (session.Document.Entities.Any(other => !ReferenceEquals(other, node) && IsNode(other) && other.Properties[IdKey] == id))
            throw new ArgumentException($"Navigation ID '{id}' is already in use.");
        string oldId = node.Properties[IdKey];
        if (oldId == id && node.Properties.GetValueOrDefault(LayerKey, "ground") == layer) return;
        var incoming = new List<(MapEntity Source, Link[] Links)>();
        if (oldId != id)
            incoming.AddRange(session.Document.Entities.Where(IsNode)
                .Select(source => (Source: source, Links: ReadLinks(source))));
        session.Edit(() =>
        {
            node.Properties[IdKey] = id;
            if (layer == "ground") node.Properties.Remove(LayerKey);
            else node.Properties[LayerKey] = layer;
            if (oldId == id) return;
            foreach (var (source, links) in incoming)
            {
                if (links.Any(link => link.Target == oldId))
                    WriteLinks(source, links.Select(link => link.Target == oldId ? link with { Target = id } : link));
            }
        });
    }

    internal static void AddLink(EditorSession session, MapEntity source, string target, string type, bool oneWay)
    {
        if (!IsNode(source)) throw new ArgumentException("Select a navigation point.");
        ValidateId(target);
        if (source.Properties[IdKey] == target) throw new ArgumentException("A navigation point cannot link to itself.");
        MapEntity? destination = session.Document.Entities.FirstOrDefault(node => IsNode(node) && node.Properties[IdKey] == target);
        if (destination is null)
            throw new ArgumentException($"Navigation point '{target}' does not exist.");
        Link[] links = ReadLinks(source);
        if (links.Any(link => link.Target == target)) throw new ArgumentException($"A link to '{target}' already exists.");
        var link = new Link(target, type, oneWay);
        ValidateLink(source, destination, link);
        session.Edit(() => WriteLinks(source, [.. links, link]));
    }

    private static void ValidateLink(MapEntity source, MapEntity destination, Link link)
    {
        string id = source.Properties[IdKey];
        if (!LinkTypes.Contains(link.Type, StringComparer.Ordinal))
            throw new ArgumentException($"Navigation link from '{id}' has an invalid type.");
        if (!source.TryGetOrigin(out Vector3 from) || !destination.TryGetOrigin(out Vector3 to) || from == to)
            throw new ArgumentException($"'{id}' and '{link.Target}' need distinct positions.");
        if (link.Type == "blocked" && link.OneWay)
            throw new ArgumentException("Blocking a connection applies in both directions.");
        float run = Vector2.Distance(new(from.X, from.Y), new(to.X, to.Y));
        if (link.Type == "stairs" && run is < 1 or > 640)
            throw new ArgumentException($"The stairs from '{id}' need a horizontal run of 1 to 640 units. Add a point at each landing.");
        if (link.Type == "ladder" && (!link.OneWay || to.Z <= from.Z || run < 8))
            throw new ArgumentException($"The ladder from '{id}' needs a one-way link to a higher landing at least 8 units beyond the approach.");
        if (link.Type == "drop" && (!link.OneWay || to.Z >= from.Z))
            throw new ArgumentException($"The drop from '{id}' needs a one-way link to a lower landing.");
        if (ReadLinks(destination).Any(other => other.Target == id && (!other.OneWay || !link.OneWay)))
            throw new ArgumentException($"'{link.Target}' already links to '{id}'. Only two one-way links can share a pair of points.");
    }

    internal static void RemoveLink(EditorSession session, MapEntity source, Link link)
    {
        if (!IsNode(source)) return;
        Link[] links = ReadLinks(source);
        if (!links.Contains(link)) return;
        session.Edit(() => WriteLinks(source, links.Where(existing => existing != link)));
    }

    internal static Link[] ReadLinks(MapEntity node)
    {
        string value = node.Properties.GetValueOrDefault(LinksKey, "");
        if (value.Length == 0) return [];
        return value.Split(';').Select(entry =>
        {
            string[] parts = entry.Split('|');
            if (parts.Length != 3 || parts[2] is not ("0" or "1"))
                throw new ArgumentException($"Navigation point '{node.Properties.GetValueOrDefault(IdKey)}' has an invalid link. Edit nav_links in Entity properties.");
            return new Link(parts[0], parts[1], parts[2] == "1");
        }).ToArray();
    }

    private static void WriteLinks(MapEntity node, IEnumerable<Link> links)
    {
        string value = string.Join(";", links.Select(link => $"{link.Target}|{link.Type}|{(link.OneWay ? 1 : 0)}"));
        if (value.Length == 0) node.Properties.Remove(LinksKey);
        else node.Properties[LinksKey] = value;
    }

    internal static string Export(MapDocument document)
    {
        MapEntity[] nodes = document.Entities.Where(IsNode).ToArray();
        if (nodes.Length == 0) throw new ArgumentException("Place at least one navigation point before exporting.");
        var names = new Dictionary<string, MapEntity>(StringComparer.Ordinal);
        foreach (MapEntity node in nodes)
        {
            string id = node.Properties[IdKey];
            ValidateId(id);
            if (!names.TryAdd(id, node)) throw new ArgumentException($"Navigation ID '{id}' is used more than once.");
            if (!node.TryGetOrigin(out _)) throw new ArgumentException($"Navigation point '{id}' needs a valid origin.");
            try { ValidateId(node.Properties.GetValueOrDefault(LayerKey, "ground")); }
            catch (ArgumentException) { throw new ArgumentException($"Navigation point '{id}' has an invalid layer."); }
        }
        var builder = new StringBuilder();
        builder.AppendLine(@"#include maps\mp\ai\_bot_paths;");
        builder.AppendLine();
        builder.AppendLine("navigation()");
        builder.AppendLine("{");
        builder.AppendLine("    nav = createNavigation( 1 );");
        foreach (MapEntity node in nodes)
        {
            string id = node.Properties[IdKey];
            node.TryGetOrigin(out Vector3 origin);
            builder.AppendLine(FormattableString.Invariant($"    nav addNode( \"{id}\", ( {origin.X:0.######}, {origin.Y:0.######}, {origin.Z:0.######} ) );"));
            string layer = node.Properties.GetValueOrDefault(LayerKey, "ground");
            if (layer != "ground") builder.AppendLine($"    nav setLayer( \"{id}\", \"{layer}\" );");
        }
        foreach (MapEntity node in nodes)
        {
            string id = node.Properties[IdKey];
            var targets = new HashSet<string>(StringComparer.Ordinal);
            foreach (Link link in ReadLinks(node))
            {
                ValidateId(link.Target);
                if (!names.TryGetValue(link.Target, out var destination)) throw new ArgumentException($"Navigation link from '{id}' targets missing point '{link.Target}'.");
                if (id == link.Target) throw new ArgumentException($"Navigation point '{id}' links to itself.");
                if (!targets.Add(link.Target)) throw new ArgumentException($"Navigation point '{id}' links to '{link.Target}' more than once.");
                ValidateLink(node, destination, link);
                if (link.Type == "blocked")
                {
                    builder.AppendLine($"    nav disconnect( \"{id}\", \"{link.Target}\" );");
                    continue;
                }
                string type = link.Type == "walk" && !link.OneWay ? "" : $", \"{link.Type}\"";
                string direction = link.OneWay ? ", true" :
                    link.Type is "jump" or "mantle" ? ", false" : "";
                builder.AppendLine($"    nav connect( \"{id}\", \"{link.Target}\"{type}{direction} );");
            }
        }
        builder.AppendLine("    return nav;");
        builder.AppendLine("}");
        return builder.ToString();
    }

    private static void ValidateId(string id)
    {
        if (id.Length == 0 || !(char.IsAsciiLetter(id[0]) || id[0] == '_') ||
            id.Any(character => !(char.IsAsciiLetterOrDigit(character) || character == '_')))
            throw new ArgumentException("Navigation IDs must start with a letter or underscore and contain only letters, numbers and underscores.");
    }
}
