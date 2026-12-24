// Radiant's adjustment controls operate on the composited display RGB.
struct FilmSettings {
    adjustment: vec4f,
    lightTint: vec4f,
    darkTint: vec4f,
    underwater: vec4f,
}

@group(0) @binding(0) var scene: texture_2d<f32>;
@group(0) @binding(1) var<uniform> film: FilmSettings;

@fragment fn applyFilm(input: VertexOutput) -> @location(0) vec4f {
    let pixel = textureLoad(scene, vec2i(input.position.xy), 0).rgb;
    let rgb = mix(pixel, film.underwater.rgb, film.underwater.a);
    let adjusted = saturate((rgb - 0.5) * film.adjustment.y + 0.5 + film.adjustment.x);
    let brightness = dot(adjusted, vec3f(0.2126, 0.7152, 0.0722));
    let color = mix(adjusted, vec3f(brightness), film.adjustment.z);
    let tint = mix(film.darkTint.rgb, film.lightTint.rgb, smoothstep(0.25, 0.75, brightness));
    return vec4f(saturate(color * tint), 1.0);
}
