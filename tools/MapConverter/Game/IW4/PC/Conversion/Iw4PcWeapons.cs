using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using IW4.Formats.SourceFormat.Weapon;
using IW4.Game.Assets;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.RawFile;
using IW4.Game.Assets.Weapon;
using IW4.Game.Assets.XAnim;
using IW4.Game.Zone;
using IW4.Linker.Contracts;
using IW4.Loaders.Database;
using IW4.Studio.Documents;
using MapConverter.Game.IW4.PC.Rules;
using static MapConverter.Game.IW4.PS3.Conversion.Ps3MapPackage;

namespace MapConverter.Game.IW4.PC.Conversion;

internal static class Iw4PcWeapons
{
    internal static void Add(ZipArchive archive, string map, string directory,
        List<BaseAsset> assets, CancellationToken token)
    {
        const string prefix = "weapons/mp/";
        var sources = archive.Entries.Where(e => e.FullName == prefix + e.Name && e.Name.Length != 0)
            .OrderBy(e => e.Name, StringComparer.Ordinal).ToArray();
        var snowballs = Iw4PcWeaponRules.Snowballs(map);
        if (sources.Length == 0 && snowballs.Length == 0) return;

        var owned = assets.Where(a => !IsExternal(a)).ToDictionary(AssetKey.FromDefinition);
        using var session = new DbLoadSession();
        session.DB_LoadXZone(Path.Combine(directory, "code_post_gfx_mp.ff"), captureZoneObject: false);
        var common = session.DB_LoadXZone(Path.Combine(directory, "common_mp.ff"), captureZoneObject: false);
        var stock = common.Context.AssetPool;
        var newNames = new List<string>();
        foreach (var entry in sources)
        {
            token.ThrowIfCancellationRequested();
            string name = entry.Name;
            if (entry.Length is < 1 or > 1048576 || !Regex.IsMatch(name, @"\A[a-zA-Z0-9_]+_mp\z"))
                throw new InvalidDataException($"Invalid multiplayer weapon entry '{entry.FullName}'.");
            string template = Iw4PcWeaponRules.TemplateName(name);
            var baseline = Template(template);
            try
            {
                using var stream = entry.Open();
                var fields = WeaponExchange.ReadSourceFields(stream);
                Iw4PcWeaponRules.NormalizeFields(map, name, fields, owned.Values);
                foreach (var (key, value) in fields)
                {
                    if (value.Length == 0 || !TryAnimationSlot(key, out var slot)) continue;
                    if (Resolve(XAssetType.XAnim, value) is not XAnimPartsAsset { Name: { } resolvedName } animation)
                        throw new InvalidDataException($"Missing animation '{value}' for '{key}'.");
                    if (slot is WeaponAnimationSlot.AdsUp or WeaponAnimationSlot.AdsDown &&
                        (animation.AnimationFlags & XAnimFlags.Loop) != 0)
                        throw new InvalidDataException($"ADS animation '{resolvedName}' for '{key}' cannot loop.");
                    fields[key] = resolvedName;
                }
                var changes = WeaponExchange.ReadSourceChanges(fields, baseline);
                string packaged = Iw4PcWeaponRules.PackageName(map, name);
                Register(WeaponSourceImport.CreateVariant(packaged, baseline, changes, Resolve));
                if (packaged != template) newNames.Add(packaged);
            }
            catch (InvalidDataException e)
            {
                throw new InvalidDataException($"Cannot convert '{entry.FullName}': {e.Message}", e);
            }
        }
        foreach (var (name, _, radius, centerZ) in snowballs)
        {
            token.ThrowIfCancellationRequested();
            var baseline = Template(name);
            string packaged = Iw4PcWeaponRules.PackageName(map, name);
            if (Resolve(XAssetType.Material, "mc/snow_soft2") is not MaterialAsset snow ||
                baseline.Definition?.GunModels.FirstOrDefault() is not { } view ||
                baseline.Definition.Projectile.Model is not { } projectile)
                throw new InvalidDataException($"Missing snow material or grenade models for '{name}'.");

            // Use the PS3 grenade rig in first person and its tag_weapon / tag_fx
            // rig for the world and missile. Everything else comes from common_mp.
            string held = "viewmodel_" + packaged;
            string thrown = "projectile_" + packaged;
            Register(Iw4PcSnowballModel.Create(held, view, "tag_clip", snow, radius, centerZ, Register));
            Register(Iw4PcSnowballModel.Create(thrown, projectile, "tag_weapon", snow, radius, centerZ, Register));
            var changes = new Dictionary<string, string>
            {
                ["gunModel"] = held, ["worldModel"] = thrown, ["projectileModel"] = thrown
            };
            Register(WeaponSourceImport.CreateVariant(packaged, baseline, changes, Resolve));
            newNames.Add(packaged);
        }
        if (newNames.Count != 0) AddStartupCalls(map, assets, newNames);

        WeaponAsset Template(string name) =>
            stock.TryResolve(XAssetType.Weapon, name, out WeaponAsset? weapon) && weapon?.Definition is not null
                ? weapon : throw new InvalidDataException($"No PS3 weapon template '{name}'.");

        void Register(BaseAsset asset)
        {
            if (!owned.TryAdd(AssetKey.FromDefinition(asset), asset))
                throw new InvalidDataException($"Duplicate map asset '{asset.SerializedAssetName}'.");
            assets.Add(asset);
        }

        BaseAsset? Resolve(XAssetType type, string name)
        {
            var key = AssetKey.FromWireName(CanonicalAssetFamily.FromSerializedType(type), name);
            if (owned.TryGetValue(key, out var local)) return local;
            return stock.TryResolve(type, name, out BaseAsset? shared) && shared is not null &&
                !IsExternal(shared) ? shared : null;
        }
    }

    private static bool TryAnimationSlot(string key, out WeaponAnimationSlot slot) =>
        WeaponExchange.TryGetAnimationSlot(key, out slot) ||
        (key.Length > 1 && key[^1] is 'R' or 'L' && WeaponExchange.TryGetAnimationSlot(key[..^1], out slot));

    private static void AddStartupCalls(string map, List<BaseAsset> assets, List<string> names)
    {
        // The map's main script calls this function during startup. Let IW4
        // register new names without assigning fixed weapon or ammo indices.
        string path = $"maps/mp/{map}_precache.gsc";
        int index = assets.FindIndex(a => a is RawFileAsset file && file.Name == path);
        if (index < 0 || assets[index] is not RawFileAsset { CompressedLen: 0, Buffer: { } bytes } script)
            throw new InvalidDataException($"Missing editable map weapon precache script '{path}'.");
        string source = Encoding.Latin1.GetString(bytes, 0, script.Len);
        var main = Regex.Match(source, @"(?m)^[ \t]*main\s*\(\s*\)\s*\{");
        if (!main.Success) throw new InvalidDataException($"Missing main function in '{path}'.");
        var calls = new StringBuilder();
        foreach (string name in names)
            calls.Append($"\r\n\tprecacheItem( \"{name}\" );");
        foreach (var (name, x, y, z) in Iw4PcWeaponRules.PickupOrigins(map))
        {
            if (names.Contains(name))
                calls.Append(CultureInfo.InvariantCulture, $"\r\n\tspawn( \"weapon_{name}\", ({x}, {y}, {z}) );");
        }
        var (startup, functions) = Iw4PcWeaponRules.EquipmentScript(map, names);
        if (startup.Length != 0) calls.Append("\r\n\t").Append(startup);
        source = source.Insert(main.Index + main.Length, calls.ToString()) + functions.ReplaceLineEndings("\r\n");
        byte[] buffer = Encoding.Latin1.GetBytes(source + '\0');
        assets[index] = new RawFileAsset { Name = path, Buffer = buffer, Len = buffer.Length - 1 };
    }
}
