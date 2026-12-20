namespace MapConverter.Game.IW4.PC.Rules

open System.IO
open System.Numerics
open IW4.Game.Assets.Image

module internal Iw4PcImageRules =
    // Inline pixels belong to the zone. Only streamed images may participate
    // in the PS3 image cache lifecycle.
    let RequireZoneOwnership(image: GfxImageAsset) =
        if image.Cached <> GfxImageCached.No &&
           (image.PayloadByteCount > 0 || image.PayloadBytes.Count > 0) then
            raise (InvalidDataException $"Resident PS3 image '{image.Name}' has its cache flag set.")

    // RSX needs a linear descriptor and row pitch for non-power-of-two screen art.
    let RequiresLinearScreen(image: GfxImageAsset) =
        not image.FormatEncoding.IsLinear &&
        not (BitOperations.IsPow2(int image.Width) && BitOperations.IsPow2(int image.Height))

    // Halve both axes together so the resident images retain the source aspect ratio.
    let rec private fit maxWidth maxHeight width height (rgba: byte[]) =
        if width <= maxWidth && height <= maxHeight then struct (width, height, rgba)
        else
            let w, h = max 1 (width / 2), max 1 (height / 2)
            let reduced = Array.zeroCreate<byte> (w * h * 4)
            let row = if height > 1 then width * 4 else 0
            for y = 0 to h - 1 do
                for x = 0 to w - 1 do
                    let a = (2 * y * width + 2 * x) * 4
                    let b = if width > 1 then a + 4 else a
                    for c = 0 to 3 do
                        let sum = int rgba[a+c] + int rgba[b+c] + int rgba[a+row+c] + int rgba[b+row+c]
                        reduced[(y * w + x) * 4 + c] <- byte ((sum + 2) / 4)
            fit maxWidth maxHeight w h reduced

    let ScreenPixels(width: int, height: int, rgba: byte[]) =
        let loading = fit 1024 576 width height rgba
        let struct (w, h, pixels) = loading
        struct (loading, fit 512 288 w h pixels)
