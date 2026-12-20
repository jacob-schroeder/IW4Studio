namespace MapConverter.Game.IW4.PC.Rules

open System
open System.IO

module internal Iw4PcAnimationRules =
    // Inverse of ConsoleXAnimReader's simple and precision quaternion decoders.
    // Rotate the largest component to the end, store its sign, and quantize
    // the other components relative to it. The linker writes high words first.
    let private packQuaternion name (source: int16[]) offset width (target: int16[]) dest =
        let mutable largest = 0
        for i = 1 to width - 1 do
            if abs (int source[offset + i]) > abs (int source[offset + largest]) then
                largest <- i
        let pivot = int source[offset + largest]
        if pivot = 0 then
            raise (InvalidDataException($"XAnim '{name}' contains a zero-length rotation."))
        let bits = if width = 2 then 14 else 15
        let scale = (1 <<< (bits - 1)) - 1
        let mask = (1 <<< bits) - 1
        let rotation = width - 1 - largest
        let sign = if pivot < 0 then width else 0
        let mutable packed = uint64 (sign ||| rotation) <<< (bits * (width - 1))
        for i = 0 to width - 2 do
            let value = source[offset + (largest + 1 + i) % width]
            let ratio = int (Math.Round(float value * float scale / float pivot))
            packed <- packed ||| (uint64 (ratio &&& mask) <<< (bits * i))
        for i = 0 to width - 2 do
            target[dest + i] <- int16 (packed >>> (16 * (width - 2 - i)))

    // PC uses two or four signed shorts per key. PS3 consumes one or three.
    // Animated keys live in randomDataShort, constant rotations in dataShort.
    let private repack name (source: int16[]) start simple full =
        if simple = 0 && full = 0 then source
        else
            let result = Array.zeroCreate<int16> (source.Length - simple - full)
            Array.blit source 0 result 0 start
            let mutable pos = start
            let mutable dest = start
            for i = 0 to simple + full - 1 do
                let width = if i < simple then 2 else 4
                packQuaternion name source pos width result dest
                pos <- pos + width
                dest <- dest + width - 1
            Array.blit source pos result dest (source.Length - pos)
            result

    let PackRotations(name: string, frames: int, counts: byte[], data: int16[], samples: int16[]) =
        let mutable cursor = 0
        let keyCount tracks =
            let mutable keys = 0
            for _ = 1 to int tracks do
                if cursor >= data.Length then
                    raise (InvalidDataException($"XAnim '{name}' is missing a track header."))
                let size = int (uint16 data[cursor])
                if size = 0 || size > frames then
                    raise (InvalidDataException($"XAnim '{name}' has an invalid track size {size}."))
                keys <- keys + size + 1
                // Short clips keep indices in dataByte. Long clips use inline
                // shorts or checkpoints into the separate frame index stream.
                cursor <- cursor + 1
                if frames >= 256 then
                    cursor <- cursor + (if size < 64 then size + 1 else (size - 1) / 256 + 2)
            keys

        let simple = keyCount counts[1]
        let full = keyCount counts[2]
        let constants = cursor
        cursor <- cursor + 2 * int counts[3] + 4 * int counts[4]
        keyCount counts[5] |> ignore
        let largeTranslations = keyCount counts[6]
        if cursor <> data.Length || 2 * simple + 4 * full + 3 * largeTranslations <> samples.Length then
            raise (InvalidDataException($"XAnim '{name}' has inconsistent PC rotation and translation streams."))

        // Normal PS3 tracks require a separate 32-bit stream. Precision tracks
        // keep the full rotations in the short streams without reordering bones.
        let buckets = [| counts[1]; 0uy; counts[2]; counts[3]; 0uy; counts[4]
                         counts[5]; counts[6]; counts[7]; counts[8] |]
        struct (buckets, repack name data constants (int counts[3]) (int counts[4]),
                repack name samples 0 simple full)
