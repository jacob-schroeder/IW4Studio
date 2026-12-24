# IW4 rendering

`IW4.Render` builds scenes, interprets RSX programs and materials, and plans
visibility, lighting, picking and draw order. It has no GPU or window dependency.

`IW4.Render.WebGpu` owns the native WebGPU device, resource lifetimes, WGSL
translation, map passes and offscreen previews. It also supplies the bounds
traversal compute pass used during Radiant lighting builds.

`IW4.Studio.Desktop` owns the map window, input, clipboard picking and preview
controls. On macOS it provides a CAMetalLayer for WebGPU presentation.

`IW4.Radiant.Desktop` owns its editable scene, viewport passes and bake policy.
It uses the shared WebGPU device and readback code for its viewport.
