struct ShadowView {
    projection: mat4x4f,
    offset: vec4f,
}
@group(0) @binding(0) var<uniform> shadow: ShadowView;

struct Cutout {
    selectors: vec4f,
    bias: f32,
}

@group(1) @binding(0) var colorMap: texture_2d<f32>;
@group(1) @binding(1) var colorSampler: sampler;
@group(1) @binding(2) var<uniform> cutout: Cutout;

struct Mask {
    @builtin(position) position: vec4f,
    @location(0) uv: vec2f,
    @location(1) alpha: f32,
}

fn project(position: vec3f, rows: Placement) -> vec4f {
    return shadow.projection * vec4f(place(rows, vec4f(position, 1.0)), 1.0);
}

@vertex fn opaqueVertex(@location(0) position: vec3f, rows: Placement) -> @builtin(position) vec4f {
    return project(position, rows);
}

@vertex fn cutoutVertex(@location(0) position: vec3f, @location(1) color: vec4f,
                        @location(2) uv: vec2f, rows: Placement) -> Mask {
    return Mask(project(position, rows), uv, color.a);
}

// Depth24Plus can be backed by floating point. Apply RSX units in fixed
// 24-bit depth space so the constant term is independent of the host format.
fn shadowDepth(z: f32) -> f32 {
    let slope = max(abs(dpdx(z)), abs(dpdy(z)));
    return depth24(z + slope * shadow.offset.x + shadow.offset.y / depth24Max);
}

@fragment fn opaqueDepth(@builtin(position) position: vec4f) -> @builtin(frag_depth) f32 {
    return shadowDepth(position.z);
}

@fragment fn testAlpha(mask: Mask) -> @builtin(frag_depth) f32 {
    let depth = shadowDepth(mask.position.z);
    let texel = textureSampleBias(colorMap, colorSampler, mask.uv, cutout.bias);
    if (remap(texel, cutout.selectors).a * mask.alpha < 128.0 / 255.0) { discard; }
    return depth;
}
