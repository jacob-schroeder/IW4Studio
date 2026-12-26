struct Frame {
    viewProjection: mat4x4<f32>,
    camera: vec4<f32>,
    instanceOrigin: vec4<f32>,
    ambient: vec4<f32>,
    sunDirection: vec4<f32>,
    sunDiffuse: vec4<f32>,
    fogColor: vec4<f32>,
    linearFogColor: vec4<f32>,
    sunFogColor: vec4<f32>,
    linearSunFogColor: vec4<f32>,
    fog: vec4<f32>,
    sunFog: vec4<f32>,
    sunFogDirection: vec4<f32>,
    lightingTransform: vec4<f32>,
    sunLookup: mat4x4f,
    shadowDirection: vec4f,
    switchPartition: vec4f,
    shadowScale: vec4f,
    spotLookup: array<mat4x4f, 4>,
    spotIndices: vec4f,
    spotFade: vec4f,
    depthProjection: vec4f,
    gameView: mat4x4f,
    projection: mat4x4f,
    gameViewProjection: mat4x4f,
    gameTime: vec4f,
    clipScale: vec4f,
    clipOffset: vec4f,
    zNear: vec4f,
    outdoorLookup: mat4x4f,
    fxPositions: array<vec4f, 4>,
    fxColors: array<vec4f, 4>,
    fxDirections: array<vec4f, 4>,
    fxFalloff: array<vec4f, 8>,
}

@group(0) @binding(0) var<uniform> frame: Frame;

struct VertexFalloff {
    parameters: vec4f,
    beginColor: vec4f,
    endColor: vec4f,
}

fn facingTint(world: vec3f, normal: vec3f, falloff: VertexFalloff) -> vec3f {
    let delta = world - frame.camera.xyz;
    let facing = dot(delta * inverseSqrt(max(dot(delta, delta), 1e-12)), normal);
    let amount = saturate(facing * facing * falloff.parameters.z + falloff.parameters.w);
    return amount * mix(falloff.endColor.rgb, falloff.beginColor.rgb, amount);
}

fn fxAttenuation(index: u32) -> f32 {
    return frame.fxFalloff[index / 4u][index % 4u];
}

fn fxIrradiance(position: vec3f, normal: vec3f) -> vec3f {
    var diffuse = vec3f(0);
    for (var i = 0u; i < 4u; i++) {
        let light = frame.fxPositions[i];
        if (light.w == 0.0) { break; }
        let delta = light.xyz - position;
        let distance = length(delta);
        let radial = distance * light.w;
        if (radial >= 1.0 || distance == 0.0) { continue; }
        let axis = delta / distance;
        var weight = saturate(dot(normal, axis));
        let spot = frame.fxDirections[i];
        let color = frame.fxColors[i];
        if (color.w > spot.w) {
            let cone = saturate((dot(spot.xyz, axis) - spot.w) / (color.w - spot.w));
            weight *= cone * cone;
        }
        let pixel = clamp(radial * 32.0 - 0.5, 0.0, 31.0);
        let low = u32(pixel);
        let intensity = mix(fxAttenuation(low), fxAttenuation(min(low + 1u, 31u)), fract(pixel));
        diffuse += color.rgb * (weight * intensity * intensity);
    }
    return diffuse;
}
