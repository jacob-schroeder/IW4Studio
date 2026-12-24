struct Post {
    bias: vec4f,
    tintBase: vec4f,
    tintDelta: vec4f,
    tintQuadratic: vec4f,
    glowSetup: vec4f,
    // Film variant (0 copy, 1 color, 2 color2) and bloom intensity.
    options: vec4f,
}

struct Filter {
    taps: array<vec4f, 8>,
    count: vec4f,
}

@group(0) @binding(0) var source: texture_2d<f32>;
@group(0) @binding(1) var linearSampler: sampler;
@group(0) @binding(2) var<uniform> post: Post;
@group(0) @binding(3) var glow: texture_2d<f32>;
@group(0) @binding(4) var<uniform> gaussian: Filter;
@group(1) @binding(0) var overlay: texture_2d<f32>;

fn luma(color: vec3f) -> f32 {
    return dot(color, vec3f(0.29907227, 0.58691406, 0.11401367));
}

// TU 1.14 uses the same film variant in postfx and glow_consistent_setup.
fn film(color: vec3f, y: f32) -> vec3f {
    if (post.options.x == 0.0) { return color; }
    let tint = post.tintBase + y * post.tintDelta;
    if (post.options.x == 1.0) { return (color * post.bias.w + y) * tint.rgb + post.bias.rgb; }
    return mix(color, vec3f(y), tint.a) * (tint.rgb + y * y * post.tintQuadratic.rgb) + post.bias.rgb;
}

fn glowSample(uv: vec2f) -> vec3f {
    let color = textureSampleLevel(source, linearSampler, uv, 0.0).rgb;
    let y = luma(color);
    return film(color, y) * saturate(y - post.glowSetup.x) * post.glowSetup.y;
}

@fragment fn setup(v: VertexOutput) -> @location(0) vec4f {
    // 0x3778F8 and 0x377668 set renderTargetSize.zw from the bound target.
    let quarter = max(textureDimensions(source) / 4u, vec2u(1u));
    let offset = 0.5 / vec2f(quarter);
    let other = vec2f(offset.x, -offset.y);
    let color = 0.25 * (glowSample(v.uv - offset) + glowSample(v.uv + offset) +
                        glowSample(v.uv - other) + glowSample(v.uv + other));
    // Both half-export setup materials set GammaWrite (0x58128812).
    let desaturated = mix(color, vec3f(luma(color)), post.glowSetup.w);
    return vec4f(packSrgb(desaturated), 1.0);
}

@fragment fn blur(v: VertexOutput) -> @location(0) vec4f {
    var sum = vec3f(0.0);
    for (var i = 0u; i < u32(gaussian.count.x); i++) {
        let tap = gaussian.taps[i];
        let a = textureSampleLevel(source, linearSampler, v.uv - tap.xy, 0.0).rgb;
        let b = textureSampleLevel(source, linearSampler, v.uv + tap.xy, 0.0).rgb;
        sum += (a + b) * tap.w;
    }
    return vec4f(sum, 1.0);
}

fn displayColor(v: VertexOutput) -> vec3f {
    let uv = v.uv;
    let color = textureSampleLevel(source, linearSampler, uv, 0.0).rgb;
    var rgb = saturate(film(color, luma(color)));
    if (post.options.y != 0.0) {
        // glow_apply_bloom uses ONE_MINUS_DST_COLOR, ONE.
        let bloom = textureSampleLevel(glow, linearSampler, uv, 0.0).rgb;
        rgb += (1.0 - rgb) * bloom * post.options.y;
    }
    // The host draws premultiplied text in physical pixels after film and bloom.
    let pixel = vec2u(v.position.xy);
    if (all(pixel < textureDimensions(overlay))) {
        let label = textureLoad(overlay, pixel, 0);
        rgb = label.rgb + rgb * (1.0 - label.a);
    }
    return rgb;
}

@fragment fn display(v: VertexOutput) -> @location(0) vec4f {
    return vec4f(displayColor(v), 1.0);
}

@fragment fn displaySrgb(v: VertexOutput) -> @location(0) vec4f {
    // Film and bloom already produce display values. Undo the extra transfer
    // that an sRGB-only surface applies on write.
    let rgb = saturate(displayColor(v));
    let high = pow((rgb + 0.055) / 1.055, vec3f(2.4));
    return vec4f(select(high, rgb / 12.92, rgb <= vec3f(0.04045)), 1.0);
}
