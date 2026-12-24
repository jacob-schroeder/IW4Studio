struct Frame {
    view_projection: mat4x4<f32>,
    eye_fog_start: vec4<f32>,
    fog_color_density: vec4<f32>,
    fog_enabled_max_sun: vec4<f32>,
    sun_direction: vec4<f32>,
    sun_color: vec4<f32>,
    sun_view_projection: mat4x4<f32>,
    water_time: vec4<f32>,
    local_shadow_atlas: vec4<f32>,
    cubic_clip: vec4<f32>,
};

struct Draw {
    model: mat4x4<f32>,
    tint: vec4<f32>,
    flags: vec4<f32>,
    material: vec4<f32>,
    maps: vec4<f32>,
    water_shape: vec4<f32>,
    water_motion: vec4<f32>,
    water_color: vec4<f32>,
    environment: vec4<f32>,
    compiled: vec4<f32>,
    primary_position_radius: vec4<f32>,
    primary_color: vec4<f32>,
    primary_direction_outer: vec4<f32>,
    primary_inner_exponent: vec4<f32>,
    compiled_sun_direction: vec4<f32>,
    compiled_sun_color: vec4<f32>,
};

struct PreviewLight {
    position_radius: vec4<f32>,
    color_exponent: vec4<f32>,
    direction_outer: vec4<f32>,
    inner_spot_primary: vec4<f32>,
};

@group(0) @binding(0) var<uniform> frame: Frame;
// Keep resources in binding order. The native Metal translation can otherwise
// sample the wave image through the material normal slot.
@group(1) @binding(0) var image: texture_2d<f32>;
@group(1) @binding(1) var image_sampler: sampler;
@group(1) @binding(2) var diffuse_lightmap: texture_2d<f32>;
@group(1) @binding(3) var sun_visibility: texture_2d<f32>;
@group(1) @binding(4) var lightmap_sampler: sampler;
@group(1) @binding(5) var wave_image: texture_2d<f32>;
@group(1) @binding(6) var wave_sampler: sampler;
@group(1) @binding(7) var foam_image: texture_2d<f32>;
@group(1) @binding(8) var normal_map: texture_2d<f32>;
@group(1) @binding(9) var detail_map: texture_2d<f32>;
@group(1) @binding(10) var specular_map: texture_2d<f32>;
@group(1) @binding(11) var normal_sampler: sampler;
@group(1) @binding(12) var detail_sampler: sampler;
@group(1) @binding(13) var specular_sampler: sampler;
@group(2) @binding(0) var<uniform> draw: Draw;
@group(3) @binding(0) var sky_image: texture_cube<f32>;
@group(3) @binding(1) var sky_sampler: sampler;
@group(0) @binding(1) var<storage, read> lights: array<PreviewLight>;
@group(0) @binding(2) var sun_shadow: texture_depth_2d;
@group(0) @binding(3) var sun_shadow_sampler: sampler_comparison;
@group(0) @binding(4) var local_shadow: texture_depth_2d;

struct LocalShadowFrame {
    view_projection: mat4x4<f32>,
    position_radius: vec4<f32>,
};
@group(0) @binding(5) var<uniform> local_shadow_frame: LocalShadowFrame;

struct Vertex {
    @location(0) position: vec3<f32>,
    @location(1) normal: vec3<f32>,
    @location(2) uv: vec2<f32>,
    @location(3) color: vec4<f32>,
    @location(4) lightmap_uv: vec2<f32>,
};

struct Fragment {
    @builtin(position) position: vec4<f32>,
    @location(0) world: vec3<f32>,
    @location(1) normal: vec3<f32>,
    @location(2) uv: vec2<f32>,
    @location(3) color: vec4<f32>,
    @location(4) water_depth: f32,
    @location(5) lightmap_uv: vec2<f32>,
    @location(6) slope: vec2f,
    @location(7) crest: f32,
};

// Port of ocean-waves.cginc, adapted from xoxor4d/cod4-shader-ocean
// (122716e5d96066c44a265fba6e3789a405a17d29) and tuxalin/water-shader.
fn ocean_height(position: vec2<f32>, timer: f32, wind: vec2<f32>) -> vec3<f32> {
    let frequency = vec4<f32>(6.2831853, 1.5707963, 2.0943951, 1.0471976) * 0.06;
    let amplitude = vec4<f32>(0.972, 0.54, 0.621, 2.6055) *
        normalize(vec4<f32>(0.28, 1.95, 1.0, 1.9));
    let across = vec2<f32>(-wind.y, wind.x);
    let d0 = wind * 0.819152 + across * 0.573576;
    let d1 = wind * 0.906308 - across * 0.422618;
    let d2 = wind * 0.422618 + across * 0.906308;
    let along = vec4<f32>(dot(position, d0), dot(position, d1),
        dot(position, d2), dot(position, wind));
    let phase = along * frequency + timer * vec4<f32>(2.449490, 1.224745, 1.414214, 1.0) +
        vec4<f32>(0.0, 1.7, 3.1, 4.4);
    let derivative = amplitude * frequency * cos(phase);
    let slope = derivative.x * d0 + derivative.y * d1 + derivative.z * d2 + derivative.w * wind;
    return vec3<f32>(dot(amplitude, sin(phase)), slope);
}

@vertex
fn vs(input: Vertex) -> Fragment {
    var output: Fragment;
    var world = draw.model * vec4<f32>(input.position, 1.0);
    output.water_depth = 0.0;
    output.slope = vec2f(0.0);
    output.crest = 0.0;
    var normal = normalize((draw.model * vec4<f32>(input.normal, 0.0)).xyz);
    if (draw.flags.y > 1.5) {
        let ocean = ocean_height(world.xy * draw.water_shape.z,
            frame.water_time.x * draw.water_motion.x, draw.water_shape.xy);
        let rise = input.color.x * ocean.x * draw.water_shape.w;
        world.z = world.z + rise;
        let gradient = (input.color.gb * 255.0 - 128.0) / 127.0 * draw.water_motion.y;
        output.slope = input.color.r * ocean.yz * (draw.water_shape.z * draw.water_shape.w) +
            gradient * (ocean.x * draw.water_shape.w);
        output.crest = rise / max(draw.water_shape.w * 2.4, 0.0001);
        output.water_depth = input.color.w * draw.water_motion.z + draw.water_motion.w + rise / 12.0;
    }
    output.position = frame.view_projection * world;
    output.world = world.xyz;
    output.normal = normal;
    output.uv = input.uv;
    output.color = input.color;
    output.lightmap_uv = input.lightmap_uv;
    return output;
}

struct SunFragment {
    @builtin(position) position: vec4<f32>,
    @location(0) uv: vec2<f32>,
    @location(1) alpha: f32,
};

@vertex
fn sun_vs(input: Vertex) -> SunFragment {
    var output: SunFragment;
    output.position = frame.sun_view_projection * draw.model * vec4<f32>(input.position, 1.0);
    output.uv = input.uv;
    output.alpha = input.color.a;
    return output;
}

@fragment
fn sun_fs(input: SunFragment) {
    if (draw.material.x > 0.5) {
        let alpha = textureSample(image, image_sampler, input.uv).a * input.alpha;
        if (!passesAlphaTest(alpha, draw.material.x)) {
            discard;
        }
    }
}

struct LocalShadowFragment {
    @builtin(position) position: vec4<f32>,
    @location(0) world: vec3<f32>,
    @location(1) uv: vec2<f32>,
    @location(2) alpha: f32,
};

@vertex
fn local_vs(input: Vertex) -> LocalShadowFragment {
    var output: LocalShadowFragment;
    let world = draw.model * vec4<f32>(input.position, 1.0);
    output.position = local_shadow_frame.view_projection * world;
    output.world = world.xyz;
    output.uv = input.uv;
    output.alpha = input.color.a;
    return output;
}

@fragment
fn local_fs(input: LocalShadowFragment) -> @builtin(frag_depth) f32 {
    if (draw.material.x > 0.5) {
        let alpha = textureSample(image, image_sampler, input.uv).a * input.alpha;
        if (!passesAlphaTest(alpha, draw.material.x)) {
            discard;
        }
    }
    return length(input.world - local_shadow_frame.position_radius.xyz) /
        local_shadow_frame.position_radius.w;
}

fn local_visibility(index: i32, from_light: vec3<f32>, radius: f32, diffuse: f32) -> f32 {
    if (frame.local_shadow_atlas.w < 0.5) { return 1.0; }
    let magnitude = abs(from_light);
    var coordinate = vec2<f32>(0.0);
    var major = 0.0;
    var face = 0;
    if (magnitude.x >= magnitude.y && magnitude.x >= magnitude.z) {
        major = magnitude.x;
        face = select(1, 0, from_light.x >= 0.0);
        coordinate = vec2<f32>(select(from_light.z, -from_light.z, from_light.x >= 0.0), -from_light.y);
    } else if (magnitude.y >= magnitude.z) {
        major = magnitude.y;
        face = select(3, 2, from_light.y >= 0.0);
        coordinate = vec2<f32>(from_light.x, select(-from_light.z, from_light.z, from_light.y >= 0.0));
    } else {
        major = magnitude.z;
        face = select(5, 4, from_light.z >= 0.0);
        coordinate = vec2<f32>(select(-from_light.x, from_light.x, from_light.z >= 0.0), -from_light.y);
    }
    let uv = vec2<f32>(0.5 + coordinate.x / max(major, 0.000001) * 0.5,
        0.5 - coordinate.y / max(major, 0.000001) * 0.5);
    let columns = i32(frame.local_shadow_atlas.x);
    let tile_size = i32(frame.local_shadow_atlas.z);
    let tile = index * 6 + face;
    let first = vec2<i32>(tile % columns, tile / columns) * tile_size;
    let pixel = first + vec2<i32>(clamp(uv * f32(tile_size), vec2<f32>(0.0),
        vec2<f32>(f32(tile_size - 1))));
    let reference = length(from_light) / radius - max(0.0005, 0.002 * (1.0 - diffuse));
    var visible = 0.0;
    for (var y = -1; y <= 1; y++) {
        for (var x = -1; x <= 1; x++) {
            let sample_pixel = clamp(pixel + vec2<i32>(x, y), first, first + vec2<i32>(tile_size - 1));
            let caster = textureLoad(local_shadow, sample_pixel, 0);
            visible = visible + select(0.0, 1.0, reference <= caster);
        }
    }
    return visible / 9.0;
}

// Radiant source geometry has no tangent stream. Reconstruct the local frame
// from screen derivatives, accounting for WebGPU's downward pixel Y axis.
fn preview_normal(input: Fragment, front: bool) -> vec3f {
    let geometric = normalize(select(-input.normal, input.normal, front));
    if (draw.maps.z < 0.5) { return geometric; }
    var xy = textureSample(normal_map, normal_sampler, input.uv).ag * 2.0 - 1.0;
    if (draw.maps.z > 1.5) {
        xy += textureSample(detail_map, detail_sampler, input.uv * draw.maps.xy).ag * 2.0 - 1.0;
    }
    let mapped = vec3f(xy, sqrt(max(1.0 - dot(xy, xy), 0.0)));
    let dx = dpdx(input.uv);
    let dy = -dpdy(input.uv);
    let a = cross(-dpdy(input.world), geometric);
    let b = cross(geometric, dpdx(input.world));
    let tangent = a * dx.x + b * dy.x;
    let bitangent = a * dx.y + b * dy.y;
    let extent = max(dot(tangent, tangent), dot(bitangent, bitangent));
    if (extent < 1e-8) { return geometric; }
    return normalize((tangent * mapped.x + bitangent * mapped.y) * inverseSqrt(extent) + geometric * mapped.z);
}

// The editor uses a broad highlight until the source technique supplies gloss.
fn preview_highlight(normal: vec3f, light: vec3f, view: vec3f, strength: f32) -> f32 {
    if (strength <= 0.0 || dot(normal, light) <= 0.0) { return 0.0; }
    return strength * pow(saturate(dot(normal, normalize(light + view))), 32.0);
}

@fragment
fn fs(input: Fragment, @builtin(front_facing) front: bool) -> @location(0) vec4<f32> {
    let normal = preview_normal(input, front);
    var specular = 0.0;
    if (draw.maps.w > 0.5) {
        specular = textureSample(specular_map, specular_sampler, input.uv).r;
    }
    if (frame.cubic_clip.w > 0.0 && draw.compiled.z > 0.5 &&
        any(abs(input.world - frame.cubic_clip.xyz) > vec3<f32>(frame.cubic_clip.w))) {
        discard;
    }
    if (draw.flags.y < -0.5) {
        return textureSample(sky_image, sky_sampler, normalize(input.world - frame.eye_fog_start.xyz));
    }
    if (draw.flags.y > 1.5) {
        return water_color(input, front);
    }
    var surface = input.color;
    if (draw.flags.x > 0.5) {
        let texel = textureSample(image, image_sampler, input.uv);
        if (draw.flags.w > 0.5) {
            surface = texel;
        } else {
            surface = texel * surface;
        }
    }
    if (!passesAlphaTest(surface.a, draw.flags.z)) {
        discard;
    }
    var rgb = surface.rgb * draw.tint.rgb;
    if (draw.flags.y > 0.5 && draw.flags.y < 1.5 && draw.compiled.x < 0.5) {
        let toward_sun = normalize(frame.sun_direction.xyz);
        let diffuse = max(dot(normal, toward_sun), 0.0);
        var visibility = 1.0;
        if (frame.fog_enabled_max_sun.w > 0.5) {
            let projected = frame.sun_view_projection * vec4<f32>(input.world, 1.0);
            let projected_xyz = projected.xyz / projected.w;
            let coordinate = vec3<f32>(projected_xyz.x * 0.5 + 0.5,
                0.5 - projected_xyz.y * 0.5, projected_xyz.z);
            if (all(coordinate.xy >= vec2<f32>(0.0)) && all(coordinate.xy <= vec2<f32>(1.0)) &&
                coordinate.z > 0.0 && coordinate.z < 1.0) {
                visibility = textureSampleCompareLevel(sun_shadow, sun_shadow_sampler,
                    coordinate.xy, coordinate.z - 0.0002);
            }
        }
        var illumination = vec3<f32>(0.24) + frame.sun_color.rgb * diffuse * visibility;
        let view = normalize(frame.eye_fog_start.xyz - input.world);
        var highlights = frame.sun_color.rgb * visibility * preview_highlight(normal, toward_sun, view, specular);
        for (var index = 0; index < i32(frame.fog_enabled_max_sun.z); index++) {
            let light = lights[index];
            let toward_light = light.position_radius.xyz - input.world;
            let distance = length(toward_light);
            var attenuation = max(1.0 - distance / light.position_radius.w, 0.0);
            if (light.inner_spot_primary.y > 0.5) {
                let facing = dot(light.direction_outer.xyz, -toward_light / max(distance, 0.0001));
                if (light.inner_spot_primary.z > 0.5) {
                    let cone = clamp((facing - light.direction_outer.w) /
                        max(light.inner_spot_primary.x - light.direction_outer.w, 0.0001), 0.0, 1.0);
                    attenuation = attenuation * pow(cone, light.color_exponent.w);
                } else {
                    let angle = acos(clamp(facing, -1.0, 1.0));
                    let cone = clamp((light.direction_outer.w - angle) /
                        max(light.direction_outer.w - light.inner_spot_primary.x, 0.0001), 0.0, 1.0);
                    attenuation = attenuation * pow(cone, light.color_exponent.w);
                }
            }
            let direction = toward_light / max(distance, 0.0001);
            let local_diffuse = max(dot(normal, direction), 0.0);
            let shadow = local_visibility(index, -toward_light, light.position_radius.w, local_diffuse);
            let radiance = light.color_exponent.rgb * attenuation * shadow;
            illumination += radiance * local_diffuse;
            highlights += radiance * preview_highlight(normal, direction, view, specular);
        }
        rgb = rgb * illumination + highlights;
    }
    if (draw.compiled.x > 0.5 && draw.compiled.x < 1.5) {
        rgb = rgb * textureSample(diffuse_lightmap, lightmap_sampler, input.lightmap_uv).rgb;
    } else if (draw.compiled.x > 1.5 && draw.compiled.x < 2.5) {
        rgb = mix(rgb, vec3<f32>(1.0, 0.0, 1.0), 0.35);
    } else if (draw.compiled.x > 2.5) {
        let diffuse = textureSample(diffuse_lightmap, lightmap_sampler, input.lightmap_uv).rgb;
        let visibility = textureSample(sun_visibility, lightmap_sampler, input.lightmap_uv).r;
        var direct = vec3<f32>(0.0);
        if (draw.compiled.y > 0.5 && draw.compiled.y < 1.5) {
            direct = draw.compiled_sun_color.rgb *
                max(dot(normal, draw.compiled_sun_direction.xyz), 0.0);
        } else if (draw.compiled.y > 1.5) {
            let toward_light = draw.primary_position_radius.xyz - input.world;
            let distance = length(toward_light);
            if (distance < draw.primary_position_radius.w) {
                let direction = toward_light / max(distance, 0.0001);
                let incidence = max(dot(normal, direction), 0.0);
                let ratio = clamp(distance / draw.primary_position_radius.w, 0.0, 1.0);
                let falloff = (1.0 - ratio) * (1.0 - ratio);
                var cone = 1.0;
                if (draw.compiled.y > 2.5) {
                    let cosine = dot(direction, draw.primary_direction_outer.xyz);
                    let factor = clamp((cosine - draw.primary_direction_outer.w) /
                        max(draw.primary_inner_exponent.x - draw.primary_direction_outer.w, 0.0001),
                        0.0, 1.0);
                    cone = pow(factor, draw.primary_inner_exponent.y);
                }
                direct = draw.primary_color.rgb * incidence * falloff * cone;
            }
        }
        rgb = rgb * sqrt(diffuse * diffuse + direct * visibility);
    }
    rgb = preview_fog(rgb, input.world);
    let alpha = surface.a * draw.tint.a;
    return vec4<f32>(select(rgb, rgb * alpha, draw.material.y > 0.5), alpha);
}

fn preview_fog(rgb: vec3f, world: vec3f) -> vec3f {
    if (frame.fog_enabled_max_sun.x > 0.5) {
        let distance = max(length(world - frame.eye_fog_start.xyz) - frame.eye_fog_start.w, 0.0);
        let fog = min(1.0 - exp(-distance * frame.fog_color_density.w), frame.fog_enabled_max_sun.y);
        return mix(rgb, frame.fog_color_density.rgb, fog);
    }
    return rgb;
}
