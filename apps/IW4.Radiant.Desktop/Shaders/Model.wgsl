struct View {
    right: vec4f,
    up: vec4f,
    depth: vec4f,
    light: vec4f,
}

struct ModelVertex {
    @builtin(position) clip: vec4f,
    @location(0) normal: vec3f,
    @location(1) uv: vec2f,
    @location(2) color: vec4f,
}

@group(0) @binding(0) var<uniform> view: View;
@group(1) @binding(0) var colorMap: texture_2d<f32>;
@group(1) @binding(1) var colorSampler: sampler;
@group(1) @binding(2) var<uniform> surface: vec4f;

@vertex fn project(@location(0) position: vec3f, @location(1) normal: vec3f,
                   @location(2) uv: vec2f, @location(3) color: vec4f) -> ModelVertex {
    let point = vec4f(position, 1.0);
    let clip = vec4f(dot(view.right, point), dot(view.up, point), dot(view.depth, point), 1.0);
    return ModelVertex(clip, normal, uv, color);
}

@fragment fn shade(input: ModelVertex) -> @location(0) vec4f {
    let texel = textureSample(colorMap, colorSampler, input.uv);
    let color = select(texel * input.color, texel, surface.z > 0.0);
    if (!passesAlphaTest(color.a, surface.x)) { discard; }
    var intensity = 1.0;
    if (dot(input.normal, input.normal) > 0.000001) {
        intensity = 0.35 + 0.65 * max(0.0, dot(normalize(input.normal), view.light.xyz));
    }
    return vec4f(color.rgb * intensity, select(1.0, color.a, surface.y > 0.0));
}
