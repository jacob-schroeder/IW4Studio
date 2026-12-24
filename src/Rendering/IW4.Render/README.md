# IW4 rendering

`IW4.Render` is the shared rendering library for Studio and Radiant. Its
backend-neutral code builds scenes, interprets RSX programs and materials,
and plans visibility, lighting, picking and draw order.

The [WebGpu](WebGpu/) folder contains the native device, resource management,
WGSL translation, map passes, offscreen previews and the bounds traversal
compute pass used during Radiant lighting builds. The project embeds its WGSL
shaders under the `IW4.Render.WebGpu` namespace.

`IW4.Studio.Desktop` owns the map window, input, clipboard picking and preview
controls. On macOS it provides a CAMetalLayer for WebGPU presentation.

`IW4.Radiant.Desktop` owns its editable scene, viewport passes and bake policy.
It uses the shared WebGPU device and readback code for its viewport.
