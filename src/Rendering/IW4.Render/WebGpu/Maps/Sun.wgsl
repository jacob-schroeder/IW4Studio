struct SunFrame {
    center: vec4f,
    spriteU: vec4f,
    spriteV: vec4f,
    spriteChannels: vec4f,
    flareChannels: vec4f,
    flareRect: vec4f,
    strength: vec4f,
    targets: vec4f,
    fadeIn: vec4f,
    fadeOut: vec4f,
}

@group(0) @binding(0) var<uniform> sun: SunFrame;
@group(0) @binding(1) var depth: texture_depth_multisampled_2d;
@group(0) @binding(2) var<storage, read_write> history: vec4f;
@group(0) @binding(3) var scene: texture_2d<f32>;
@group(0) @binding(4) var intensities: texture_2d<f32>;
@group(1) @binding(0) var image: texture_2d<f32>;
@group(1) @binding(1) var imageSampler: sampler;

@vertex fn spriteVertex(@builtin(vertex_index) index: u32) -> VertexOutput {
    let uv = vec2f(f32(index & 1u), f32(index >> 1u));
    let offset = 1.0 - 2.0 * uv;
    let p = sun.center + sun.spriteU * offset.x + sun.spriteV * offset.y;
    // Place the distant sprite on WebGPU's far plane for the finite preview projection.
    return VertexOutput(vec4f(p.xy, p.w, p.w), uv);
}

@fragment fn spriteFragment(v: VertexOutput) -> @location(0) vec4f {
    return remap(textureSample(image, imageSampler, v.uv), sun.spriteChannels);
}

// 0x395710 draws a 16x16 query with 512 possible samples at 2x. Count
// the current depth samples directly, including clipped pixels in the denominator.
fn coverage() -> f32 {
    if (sun.center.w <= 0.0) { return 0.0; }
    let size = vec2i(textureDimensions(depth));
    let samples = i32(textureNumSamples(depth));
    let pixel = (sun.flareRect.xy * vec2f(0.5, -0.5) + 0.5) * vec2f(size);
    let start = vec2i(round(pixel)) - 8;
    let end = min(start + 16, size);
    var count = 0;
    for (var y = max(start.y, 0); y < end.y; y++) {
        for (var x = max(start.x, 0); x < end.x; x++) {
            for (var s = 0; s < samples; s++) {
                let z = textureLoad(depth, vec2i(x, y), s);
                count += select(0, 1, z >= 1.0 - 0.0005);
            }
        }
    }
    return f32(count) / f32(256 * samples);
}

// One invocation owns each view's history. 0x394E88 limits the change
// by elapsed milliseconds divided by the authored fade duration.
@fragment fn visibility(v: VertexOutput) -> @location(0) vec4f {
    // Reuse the measured coverage while only the fade is advancing.
    var visible = history.w;
    if (sun.strength.w != 0.0) { visible = coverage(); }
    let targetLevel = sun.targets.xyz * visible;
    let duration = select(sun.fadeOut.xyz, sun.fadeIn.xyz, targetLevel > history.xyz);
    let stepSize = select(vec3f(1.0), sun.targets.w / max(duration, vec3f(1.0)), duration > vec3f(0.0));
    let level = clamp(targetLevel, history.xyz - stepSize, history.xyz + stepSize);
    history = vec4f(level, visible);
    let intensity = level * sun.strength.xyz;
    // The packed flare vertex uses RGB intensity. $glare_blind uses glare
    // in RGB and blind in alpha, gated by the unquantized blind value.
    let blindGlare = select(vec2f(0.0), intensity.yz, intensity.y > 0.01);
    return vec4f(intensity.x, blindGlare, 1.0);
}

fn composite(v: VertexOutput, addition: vec3f) -> vec4f {
    let color = textureLoad(scene, vec2i(v.position.xy), 0).rgb;
    let amount = textureLoad(intensities, vec2i(0), 0);
    let lit = saturate(color + addition * amount.x);
    return vec4f(lit * (1.0 - amount.y) + amount.z, 1.0);
}

@fragment fn blind(v: VertexOutput) -> @location(0) vec4f {
    return composite(v, vec3f(0.0));
}

@fragment fn flare(v: VertexOutput) -> @location(0) vec4f {
    // 0x3950D0 emits (+x,+y), (+x,-y), (-x,-y), (-x,+y) with UVs from 0x394F40.
    let ndc = v.uv * vec2f(2.0, -2.0) + vec2f(-1.0, 1.0);
    let uv = 0.5 - 0.5 * ((ndc - sun.flareRect.xy) / max(sun.flareRect.zw, vec2f(0.000001))).yx;
    let dx = dpdx(uv);
    let dy = dpdy(uv);
    var color = vec3f(0.0);
    if (all(uv >= vec2f(0.0)) && all(uv <= vec2f(1.0)) && sun.strength.x > 0.0) {
        color = remap(textureSampleGrad(image, imageSampler, uv, dx, dy), sun.flareChannels).rgb;
    }
    return composite(v, color);
}
