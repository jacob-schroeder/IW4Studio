using IW4.Game.Assets.Fx;
using IW4.Game.Assets.ImpactFx;
using IW4.Game.Assets.Material;
using IW4.Game.Assets.Weapon;
using IW4.Game.Zone;
using IW4.Render;
using IW4.Render.EditorPreview;
using IW4.Render.Navigation;
using IW4.Render.SceneBuilding;
using IW4.Runtime.Assets;
using IW4.Studio.Desktop.Rendering.Audio;
using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.Rendering.WalkWeapons;

internal static class WalkWeaponEffectLoader
{
    internal static WalkWeaponEffects Load(FastFileWorkspace workspace, WeaponDef definition,
        WeaponImpactType impactType, string? missingFlashTag, CancellationToken cancellationToken)
    {
        XAssetPool pool = workspace.LoadedZone.Context.AssetPool;
        var diagnostics = new List<string>();
        var cache = new Dictionary<FxEffectDefAsset, FxSpritePreview?>();
        // 0x89A50 uses the view pointer at +0x48 only when the attachment resolves.
        FxSpritePreview? flash = missingFlashTag is null ? Resolve(definition.FlashEffects.View) : null;
        if (missingFlashTag is not null && definition.FlashEffects.View is not null)
            diagnostics.Add($"The viewmodel has no {missingFlashTag} attachment for its muzzle effect.");

        // PS3 0x89FC0 selects entry rows independently of the sound banks at 0x7DF88.
        var (row, bank) = impactType switch
        {
            WeaponImpactType.BulletSmall => (0, "bullet_small"),
            WeaponImpactType.BulletLarge => (2, "bullet_large"),
            WeaponImpactType.BulletAp => (8, "bullet_ap"),
            WeaponImpactType.BulletExplode => (4, "bullet_explode"),
            WeaponImpactType.Shotgun => (5, "bulletspray_small"),
            WeaponImpactType.ShotgunExplode => (7, "bullet_explode"),
            _ => (-1, null)
        };
        (FxSpritePreview? Effect, string Alias)[] impacts = [];
        if (definition.WeaponType == WeaponType.Bullet && bank is not null)
        {
            FxImpactEntry? entry = ResolveEntry(pool, row);
            if (entry is null) diagnostics.Add($"No loaded ImpactFx entry for {impactType}.");
            impacts = new (FxSpritePreview?, string)[FxImpactEntry.SurfaceEffectCount];
            for (int i = 0; i < impacts.Length; i++)
            {
                var surface = (MaterialSurfaceType)i;
                // 0x8A048 uses a separate flesh band. Map collision has no entity hit location.
                var effect = surface == MaterialSurfaceType.Flesh
                    ? entry?.FleshEffects.ElementAtOrDefault((int)FxFleshType.BodyNonFatal)
                    : entry?.SurfaceEffects.ElementAtOrDefault(i);
                impacts[i] = (Resolve(effect), LiveSoundBank.SurfaceAlias(pool, bank, surface));
            }
        }

        return new WalkWeaponEffects(definition, flash, impacts)
        {
            Materials = BuildMaterials(),
            Diagnostics = diagnostics
        };

        FxSpritePreview? Resolve(FxEffectDefAsset? reference)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reference?.Name is not { Length: > 0 } name) return null;
            if (!pool.TryResolve(XAssetType.Fx, name, out FxEffectDefAsset? effect) || effect is null)
                effect = reference;
            if (cache.TryGetValue(effect, out var preview)) return preview;
            try
            {
                preview = FxSpritePreview.Load(effect, pool);
                if (!string.IsNullOrEmpty(preview.Notice)) diagnostics.Add($"FX '{name}' - {preview.Notice}");
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentException or OverflowException)
            {
                diagnostics.Add($"FX '{name}' - {error.Message}");
            }
            cache.Add(effect, preview);
            return preview;
        }

        XModelRenderScene? BuildMaterials()
        {
            var effects = cache.Values.OfType<FxSpritePreview>().ToArray();
            if (!effects.Any(effect => effect.HasDrawableElements || effect.HasLights)) return null;
            string[] materials = effects.SelectMany(effect => effect.Materials).Distinct(StringComparer.Ordinal).ToArray();
            try
            {
                var scene = FxMaterialSceneBuilder.Build(materials,
                    WorkspaceRenderAssetSource.Create(workspace, "Walk weapon FX"),
                    new WorkspaceGfxImagePayloadResolver(workspace), cancellationToken);
                diagnostics.AddRange(scene.Diagnostics);
                return scene;
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentException or OverflowException)
            {
                diagnostics.Add($"Weapon FX materials - {error.Message}");
                return null;
            }
        }
    }

    private static FxImpactEntry? ResolveEntry(XAssetPool pool, int row)
    {
        // Stock maps override common_mp's empty-name table. code_post_gfx_mp also provides "default".
        if (!pool.TryResolve(XAssetType.ImpactFx, string.Empty, out FxImpactTableAsset? table) ||
            table is not { Entries.Count: > 0 })
            pool.TryResolve(XAssetType.ImpactFx, "default", out table);
        return table?.Entries.ElementAtOrDefault(row);
    }
}
