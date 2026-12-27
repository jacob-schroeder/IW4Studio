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
    overlay_tint1: vec4f,
    overlay_tint2: vec4f,
    overlay_environment1: vec4f,
    overlay_environment2: vec4f,
    overlay_detail: vec4f,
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
@group(1) @binding(14) var overlay_color1: texture_2d<f32>;
@group(1) @binding(15) var overlay_color1_sampler: sampler;
@group(1) @binding(16) var overlay_normal1: texture_2d<f32>;
@group(1) @binding(17) var overlay_normal1_sampler: sampler;
@group(1) @binding(18) var overlay_specular1: texture_2d<f32>;
@group(1) @binding(19) var overlay_specular1_sampler: sampler;
@group(1) @binding(20) var overlay_color2: texture_2d<f32>;
@group(1) @binding(21) var overlay_color2_sampler: sampler;
@group(1) @binding(22) var overlay_normal2: texture_2d<f32>;
@group(1) @binding(23) var overlay_normal2_sampler: sampler;
@group(1) @binding(24) var overlay_specular2: texture_2d<f32>;
@group(1) @binding(25) var overlay_specular2_sampler: sampler;
@group(1) @binding(26) var overlay_detail: texture_2d<f32>;
@group(1) @binding(27) var overlay_detail_sampler: sampler;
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
    @location(5) overlay_uvs: vec4f,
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
    @location(8) overlay_uvs: vec4f,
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
    // A sky shell can extend past the far plane at its corners. Keep the
    // original ray for cubemap sampling and only clamp its projected depth.
    if (draw.flags.y < -0.5) {
        output.position.z = min(output.position.z, output.position.w);
    }
    output.world = world.xyz;
    output.normal = normal;
    output.uv = input.uv;
    output.color = input.color;
    output.lightmap_uv = input.lightmap_uv;
    output.overlay_uvs = input.overlay_uvs;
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

// Source geometry has no tangent stream. Reconstruct a frame per UV set so
// rotated and mirrored overlay normals can be projected onto the base frame.
fn surface_frame(input: Fragment, geometric: vec3f, uv: vec2f) -> mat3x3f {
    let dx = dpdx(uv);
    let dy = -dpdy(uv);
    let a = cross(-dpdy(input.world), geometric);
    let b = cross(geometric, dpdx(input.world));
    let tangent = a * dx.x + b * dy.x;
    let bitangent = a * dx.y + b * dy.y;
    let scale = inverseSqrt(max(max(dot(tangent, tangent), dot(bitangent, bitangent)), 1e-8));
    return mat3x3f(tangent * scale, bitangent * scale, geometric);
}

fn albedo(texel: vec4f, tint: vec3f) -> vec4f {
    let rgb = select(texel.rgb, texel.rgb * texel.rgb, draw.compiled.w > 0.5);
    return vec4f(rgb * tint, texel.a);
}

fn base_response(input: Fragment, texel: vec4f) -> SurfaceResponse {
    var response: SurfaceResponse;
    response.color = albedo(texel, draw.tint.rgb);
    if (draw.maps.z > 0.5) {
        let encoded = textureSample(normal_map, normal_sampler, input.uv).ag;
        response.xy = select(encoded * 2.0 - 1.0, slope(encoded), draw.compiled.w > 0.5);
        if (draw.maps.z > 1.5) {
            response.xy += textureSample(detail_map, detail_sampler, input.uv * draw.maps.xy).ag * 2.0 - 1.0;
        }
    }
    if (draw.maps.w > 0.5) {
        let spec = textureSample(specular_map, specular_sampler, input.uv);
        response.specular = spec.rgb * spec.rgb;
        response.gloss = spec.a;
        response.environment = draw.environment.xyz;
    }
    return response;
}

fn preview_highlight(normal: vec3f, light: vec3f, view: vec3f, response: SurfaceResponse) -> vec3f {
    if (dot(normal, light) <= 0.0) { return vec3f(0); }
    if (any(response.environment != vec3f(0))) {
        return response.specular * environmentFresnel(response.environment, normal, -view) *
            glossHighlight(response.gloss, reflect(-view, normal), light);
    }
    return vec3f(sqrt(response.specular.r) * pow(saturate(dot(normal, normalize(light + view))), 32.0));
}

@fragment
fn fs(input: Fragment, @builtin(front_facing) front: bool) -> @location(0) vec4<f32> {
    if (draw.flags.y < -0.5) {
        return textureSample(sky_image, sky_sampler, normalize(input.world - frame.eye_fog_start.xyz));
    }
    if (draw.flags.y > 1.5) { return water_color(input, front); }
    var texel = input.color;
    if (draw.flags.x > 0.5) {
        let color = textureSample(image, image_sampler, input.uv);
        texel = select(color * input.color, color, draw.flags.w > 0.5);
    }
    let geometric = normalize(select(-input.normal, input.normal, front));
    return shade_surface(input, surface_frame(input, geometric, input.uv), base_response(input, texel));
}

fn shade_surface(input: Fragment, basis: mat3x3f, response: SurfaceResponse) -> vec4f {
    if (frame.cubic_clip.w > 0.0 && draw.compiled.z > 0.5 &&
        any(abs(input.world - frame.cubic_clip.xyz) > vec3<f32>(frame.cubic_clip.w))) {
        discard;
    }
    let surface = response.color;
    if (!passesAlphaTest(surface.a, draw.flags.z)) { discard; }
    var rgb = surface.rgb;
    if (draw.material.w > 0.5) {
        let control = saturate(input.color.a);
        return vec4f(mix(vec3f(1.0), rgb, control), control);
    }
    let z = select(sqrt(max(1.0 - dot(response.xy, response.xy), 0.0)), 1.0, draw.compiled.w > 0.5);
    let normal = normalize(basis * vec3f(response.xy, z));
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
        var highlights = frame.sun_color.rgb * visibility * preview_highlight(normal, toward_sun, view, response);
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
            highlights += radiance * preview_highlight(normal, direction, view, response);
        }
        rgb = rgb * illumination + highlights;
    }
    if (draw.compiled.w > 0.5 || draw.compiled.x > 2.5) {
        let original_bake = draw.compiled.w > 0.5;
        let uv = input.lightmap_uv * vec2f(1, select(1.0, 0.5, original_bake));
        let upper = textureSample(diffuse_lightmap, lightmap_sampler, uv);
        var diffuse = upper.rgb * upper.rgb;
        if (original_bake) {
            let lower = textureSample(diffuse_lightmap, lightmap_sampler, uv + vec2f(0, 0.5));
            diffuse = bakedIrradiance(upper, lower, response.xy);
        }
        let visibility = textureSample(sun_visibility, lightmap_sampler, input.lightmap_uv).r;
        var direction = draw.compiled_sun_direction.xyz;
        var radiance = draw.compiled_sun_color.rgb;
        if (draw.compiled.y > 1.5) {
            let toward_light = draw.primary_position_radius.xyz - input.world;
            let distance = length(toward_light);
            direction = toward_light / max(distance, 0.0001);
            let falloff = 1.0 - saturate(distance / draw.primary_position_radius.w);
            var cone = 1.0;
            if (draw.compiled.y > 2.5) {
                let cosine = dot(direction, draw.primary_direction_outer.xyz);
                let factor = saturate((cosine - draw.primary_direction_outer.w) /
                    max(draw.primary_inner_exponent.x - draw.primary_direction_outer.w, 0.0001));
                cone = pow(factor, draw.primary_inner_exponent.y);
            }
            radiance = draw.primary_color.rgb * falloff * falloff * cone;
        }
        let direct = radiance * visibility * saturate(dot(normal, direction));
        if (original_bake) {
            let incident = normalize(input.world - frame.eye_fog_start.xyz);
            let reflected = reflect(incident, normal);
            var spec_light = radiance * visibility * glossHighlight(response.gloss, reflected, direction);
            if (draw.material.z > 0.5) {
                // Radiant already operates in game axes. Sample the original mip chain.
                let probe = textureSampleLevel(sky_image, sky_sampler, reflected, 6.0 - 8.0 * response.gloss).rgb;
                spec_light += probe * probe;
            }
            let fresnel = environmentFresnel(response.environment, normal, incident);
            rgb = packSrgb(rgb * (diffuse + direct) + response.specular * fresnel * spec_light);
        } else {
            rgb *= sqrt(diffuse + direct);
        }
    } else if (draw.compiled.x > 1.5) {
        rgb = mix(rgb, vec3f(1.0, 0.0, 1.0), 0.35);
    } else if (draw.compiled.x > 0.5) {
        rgb *= textureSample(diffuse_lightmap, lightmap_sampler, input.lightmap_uv).rgb;
    }
    rgb = preview_fog(rgb, input.world);
    let alpha = surface.a * draw.tint.a;
    return vec4f(select(rgb, rgb * alpha, draw.material.y > 0.5), alpha);
}

fn preview_fog(rgb: vec3f, world: vec3f) -> vec3f {
    if (frame.fog_enabled_max_sun.x > 0.5) {
        let distance = max(length(world - frame.eye_fog_start.xyz) - frame.eye_fog_start.w, 0.0);
        let fog = min(1.0 - exp(-distance * frame.fog_color_density.w), frame.fog_enabled_max_sun.y);
        return mix(rgb, frame.fog_color_density.rgb, fog);
    }
    return rgb;
}
