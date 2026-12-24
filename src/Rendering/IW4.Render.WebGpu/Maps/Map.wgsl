struct Material {
    // Color layer count, alpha test, lighting route, output transfer.
    options: vec4<f32>,
    blendComponents: vec4<f32>,
    // Premultiply, fragment input linearization mask, populated texture slots, multiply layers.
    transfer: vec4<f32>,
    // World ATTR3, model ATTR3, grayscale from ATTR0.w, color program.
    modulation: vec4f,
    uvAnimation: vec4f,
    falloff: VertexFalloff,
    lightPosition: vec4<f32>,
    lightDiffuse: vec4<f32>, // RGB and shadow-allocated scene light index, or zero.
    lightSpecular: vec4<f32>,
    spotDirection: vec4f,
    spotFactors: vec4f,
    falloffPlacement: vec4f,
    environment: array<vec4<f32>, 3>,
    tint: array<vec4<f32>, 5>,
    swizzle: array<vec4<f32>, 14>,
    lodBias: array<vec4<f32>, 4>,
}

@group(0) @binding(1) var shadowAtlas: texture_depth_2d;
@group(0) @binding(2) var shadowSampler: sampler_comparison;
@group(1) @binding(0) var color0: texture_2d<f32>;
@group(1) @binding(1) var sampler0: sampler;
@group(1) @binding(2) var color1: texture_2d<f32>;
@group(1) @binding(3) var sampler1: sampler;
@group(1) @binding(4) var color2: texture_2d<f32>;
@group(1) @binding(5) var sampler2: sampler;
@group(1) @binding(6) var color3: texture_2d<f32>;
@group(1) @binding(7) var sampler3: sampler;
@group(1) @binding(8) var color4: texture_2d<f32>;
@group(1) @binding(9) var sampler4: sampler;
@group(1) @binding(10) var primaryMask: texture_2d<f32>;
@group(1) @binding(11) var maskSampler: sampler;
@group(1) @binding(12) var secondary: texture_2d<f32>;
@group(1) @binding(13) var secondarySampler: sampler;
@group(1) @binding(14) var normalMap: texture_2d<f32>;
@group(1) @binding(15) var normalSampler: sampler;
@group(1) @binding(16) var normal1: texture_2d<f32>;
@group(1) @binding(17) var normalSampler1: sampler;
@group(1) @binding(18) var normal2: texture_2d<f32>;
@group(1) @binding(19) var normalSampler2: sampler;
@group(1) @binding(20) var specularMap: texture_2d<f32>;
@group(1) @binding(21) var specularSampler: sampler;
@group(1) @binding(22) var specular1: texture_2d<f32>;
@group(1) @binding(23) var specularSampler1: sampler;
@group(1) @binding(24) var specular2: texture_2d<f32>;
@group(1) @binding(25) var specularSampler2: sampler;
@group(1) @binding(26) var reflectionProbe: texture_cube<f32>;
@group(1) @binding(27) var reflectionSampler: sampler;
@group(1) @binding(28) var modelLighting: texture_3d<f32>;
@group(1) @binding(29) var modelSampler: sampler;
@group(1) @binding(30) var<uniform> material: Material;
@group(1) @binding(31) var sky: texture_cube<f32>;
@group(1) @binding(32) var skySampler: sampler;

struct Surface {
    @location(0) position: vec3<f32>,
    @location(1) uv0: vec2<f32>,
    @location(2) uv1: vec2<f32>,
    @location(3) uv2: vec2<f32>,
    @location(4) uv3: vec2<f32>,
    @location(5) uv4: vec2<f32>,
    @location(6) weights: vec4<f32>,
    @location(7) lightUv: vec2<f32>,
    @location(8) normal: vec3<f32>,
    @location(9) lighting: vec4<f32>,
    @location(13) tangent: vec4<f32>,
    @location(14) colorOrTransform1: vec4<f32>,
    @location(15) transform2: vec4<f32>,
}

struct Varyings {
    @builtin(position) clip: vec4<f32>,
    @location(0) position: vec3<f32>,
    @location(1) uv0: vec2<f32>,
    @location(2) uv1: vec2<f32>,
    @location(3) uv2: vec2<f32>,
    @location(4) uv3: vec2<f32>,
    @location(5) uv4: vec2<f32>,
    @location(6) weights: vec4<f32>,
    @location(7) lightUv: vec2<f32>,
    @location(8) normal: vec3<f32>,
    @location(9) @interpolate(flat) lighting: vec4<f32>,
    @location(10) tangent: vec3<f32>,
    @location(11) binormal: vec3<f32>,
    @location(12) transform1: vec4<f32>,
    @location(13) transform2: vec4<f32>,
}

// TU1.14 0x38D808. The transform-only plan has its own raster state and no color writes.
@vertex fn depthVertex(@location(0) position: vec3f, rows: Placement) -> @builtin(position) vec4f {
    return frame.viewProjection * vec4f(place(rows, vec4f(position, 1.0)), 1.0);
}

@fragment fn depthFragment() -> @location(0) vec4f {
    return vec4f(0.0);
}

@vertex fn surfaceVertex(v: Surface, rows: Placement) -> Varyings {
    let world = place(rows, vec4<f32>(v.position, 1.0));
    let normal = place(rows, vec4<f32>(v.normal, 0.0));
    let tangent = place(rows, vec4<f32>(v.tangent.xyz, 0.0));
    // lp_gc and lp_amb_gc carry brightness in the magnitude of ATTR0.w.
    // Only its sign participates in the tangent frame on those programs.
    let gray = material.modulation.z != 0.0;
    let binormal = cross(normal, tangent) * select(v.tangent.w, sign(v.tangent.w), gray);
    var weights = v.weights;
    if (material.modulation.y != 0.0) { weights = v.colorOrTransform1; }
    if (gray) { weights = vec4f(vec3f(abs(v.tangent.w)), 1.0); }
    var uv = v.uv0;
    if (material.uvAnimation.w != 0.0) {
        // vertcol_simple_fog_ua_foa rotates around the texture center before scrolling.
        let time = frame.camera.w;
        let angle = time * material.uvAnimation.z;
        let axis = vec2f(cos(angle), sin(angle));
        let p = uv - 0.5;
        uv = 0.5 + p.x * axis + p.y * vec2f(-axis.y, axis.x) + time * material.uvAnimation.xy;
        weights = vec4f(weights.rgb * facingTint(world, normal, material.falloff), weights.a);
    }
    return Varyings(frame.viewProjection * vec4<f32>(world, 1.0), world,
        uv, v.uv1, v.uv2, v.uv3, v.uv4, weights, v.lightUv,
        normal, v.lighting, tangent, binormal, v.colorOrTransform1, v.transform2);
}

fn bound(slot: u32) -> bool {
    return (u32(material.transfer.z) & (1u << slot)) != 0u;
}

fn sampleMap(image: texture_2d<f32>, filtering: sampler, uv: vec2f, slot: u32) -> vec4f {
    let bias = material.lodBias[slot / 4u][slot % 4u];
    return remap(textureSampleBias(image, filtering, uv, bias), material.swizzle[slot]);
}

fn colorInput(texel: vec4f, layer: u32) -> vec4f {
    var rgb = texel.rgb;
    if ((u32(material.transfer.y) & (1u << layer)) != 0u) {
        rgb *= rgb;
    }
    rgb *= material.tint[layer].rgb;
    return vec4f(rgb, texel.a);
}

fn layerControl(weights: vec4f, channel: f32) -> f32 {
    return select(weights[u32(clamp(channel, 0.0, 3.0))], 1.0, channel < 0.0);
}

fn fogColor(rgb: vec3<f32>, position: vec3<f32>, linear: bool, tintScale: f32) -> vec3<f32> {
    let fog = frame.fog;
    if (fog.w == 0.0) { return rgb; }
    let offset = position - frame.camera.xyz;
    let distance = max(length(offset), 0.0001);
    let tint = select(frame.fogColor.rgb, frame.linearFogColor.rgb, linear) * tintScale;
    if (fog.w == 1.0) {
        let amount = clamp((distance - fog.x) / max(fog.y - fog.x, 0.0001), 0.0, 1.0);
        return mix(rgb, tint, amount * fog.z);
    }
    let visibility = max(exp(distance * fog.x + fog.y), fog.z);
    if (frame.sunFog.w == 0.0) {
        return mix(tint, rgb, clamp(visibility, 0.0, 1.0));
    }
    let cosine = dot(offset / distance, frame.sunFogDirection.xyz);
    let factor = clamp((cosine - frame.sunFog.y) * frame.sunFog.z, 0.0, 1.0);
    let sun = select(frame.sunFogColor.rgb, frame.linearSunFogColor.rgb, linear) * tintScale;
    let sunVisibility = max(exp(distance * frame.sunFog.x + fog.y), fog.z);
    return mix(mix(tint, sun, factor), rgb, clamp(mix(visibility, sunVisibility, factor), 0.0, 1.0));
}

// The recovered lm and lp programs decode AG slopes in tangent space.
fn slope(encoded: vec2f) -> vec2f {
    return encoded * vec2f(4.078125, 4.06640625) - vec2f(2.080078125, 2.064453125);
}

fn transformSlope(encoded: vec2f, transform: vec4f) -> vec2f {
    let rows = transform * 2.0078125 - 1.0;
    let xy = slope(encoded);
    return vec2f(dot(rows.xy, xy), dot(rows.zw, xy));
}

fn unit(value: vec3f) -> vec3f {
    return value * inverseSqrt(max(dot(value, value), 0.000001));
}

fn gameDirection(value: vec3f) -> vec3f {
    return vec3f(value.x, -value.z, value.y);
}

// RGB is baked irradiance. Alpha is the primary light's visibility.
fn bakedLighting(v: Varyings, xy: vec2f, normal: vec3f) -> vec4f {
    if (material.options.z == 4.0) { return v.lighting; }
    if (material.options.z == 3.0 && v.lighting.w > 0.0) {
        let peak = max(max(abs(normal.x), abs(normal.y)), abs(normal.z));
        let direction = gameDirection(normal) / max(peak, 0.000001);
        let uvw = v.lighting.xyz + direction * frame.lightingTransform.xyz;
        let tile = textureSampleLevel(modelLighting, modelSampler, uvw, 0.0);
        let expanded = 2.0 * tile.rgb;
        return vec4f(expanded * expanded, tile.a);
    }
    if (material.options.z != 2.0) { return vec4f(frame.ambient.rgb, 0.0); }

    let uv = v.lightUv * vec2f(1.0, 0.5);
    let upper = sampleMap(secondary, secondarySampler, uv, 6u);
    let lower = sampleMap(secondary, secondarySampler, uv + vec2f(0.0, 0.5), 6u);
    let local = normalize(vec3f(xy, 1.0));
    let dominant = normalize(vec3f(slope(vec2f(upper.a, lower.a)), 1.0));
    let lighting = upper.rgb * local.z + lower.rgb * saturate(dot(local, dominant));
    var visibility = 0.0;
    if (bound(5u)) { visibility = sampleMap(primaryMask, maskSampler, v.lightUv, 5u).r; }
    return vec4f(lighting * lighting, visibility);
}

struct SurfaceResponse {
    color: vec4f,
    xy: vec2f,
    specular: vec3f,
    gloss: f32,
    environment: vec3f,
}

fn blendLayer(response: SurfaceResponse, layer: vec4f, control: f32, index: u32) -> SurfaceResponse {
    var result = response;
    let base = response.color;
    if ((u32(material.transfer.w) & (1u << index)) != 0u) {
        let factor = mix(vec3f(1.0), layer.rgb, control);
        result.color = vec4f(base.rgb * factor, base.a);
        result.specular *= factor;
    } else {
        let weight = saturate(layer.a * control);
        result.color = vec4f(mix(base.rgb, layer.rgb, weight), max(base.a, weight));
    }
    return result;
}

// The b1/b2 terrain programs blend slopes by coverage. Gloss and Fresnel
// use a separate specular-strength weight from the same vertex channel.
fn blendSpecular(response: SurfaceResponse, texel: vec4f, env: vec3f, control: f32, coverage: f32) -> SurfaceResponse {
    var result = response;
    let squared = texel.rgb * texel.rgb;
    let strength = control * saturate(dot(squared, vec3f(10.0)));
    result.specular = response.specular * (1.0 - coverage) + squared * control;
    result.gloss = mix(response.gloss, texel.a, strength);
    result.environment = mix(response.environment, env, strength);
    return result;
}

// lm_spot samples the lookup row in the secondary lightmap. lp_spot uses
// the light definition's own attenuation texture in place of the world mask.
fn localAttenuation(light: vec3f, distance: f32) -> vec3f {
    let factors = material.spotFactors;
    // Only spots have a reciprocal cone width. Ordinary omni programs
    // use the same radial lookup and squared RGB without a cone term.
    var logCone = 0.0;
    var weight = 1.0;
    if (factors.x != 0.0) {
        let cone = saturate(dot(light, material.spotDirection.xyz) * factors.x + factors.y);
        logCone = log2(max(cone, 1e-30));
        weight = select(0.0, exp2(logCone * factors.z), cone > 0.0);
    }
    let radial = saturate(distance * material.lightPosition.w);
    var attenuation: vec3f;
    if (material.options.z == 2.0) {
        let uv = radial * material.falloffPlacement.xy + material.falloffPlacement.zw;
        attenuation = sampleMap(secondary, secondarySampler, uv, 6u).rgb;
    } else {
        attenuation = sampleMap(primaryMask, maskSampler, vec2f(radial, logCone), 5u).rgb;
    }
    return attenuation * attenuation * weight;
}

// Both native atlases span the full height. Clamp the comparison footprint
// to the selected tile before remapping into the combined WebGPU texture.
fn shadowCompare(uv: vec2f, depth: f32, slot: f32, spot: bool) -> f32 {
    let height = f32(textureDimensions(shadowAtlas).y);
    let width = height * select(0.5, 0.25, spot);
    let origin = vec2f(select(0.0, height * 0.5, spot), slot * width);
    let pixel = vec2f(uv.x * width + origin.x, uv.y * height);
    let clamped = clamp(pixel, origin + 0.5, origin + width - 0.5);
    return textureSampleCompareLevel(shadowAtlas, shadowSampler,
        clamped / vec2f(textureDimensions(shadowAtlas)), depth);
}

// lm_sm_sun and lp_sm_sun use the same depth for both partitions. The
// fourth lookup component is a camera term, not a perspective divisor.
fn sunVisibility(position: vec4f, baked: f32) -> f32 {
    let near = (frame.sunLookup * position).xyz;
    let far = near.xy * frame.switchPartition.w + frame.switchPartition.xy;
    let scale = frame.shadowScale;
    let edge = abs(vec4f(near.xy, far) * scale.xyxy + scale.zzzw);
    let coverage = saturate(vec2f(8.0) - max(edge.xz, edge.yw));
    var visibility = baked;
    if (coverage.y > 0.0) {
        visibility = mix(baked, shadowCompare(far, near.z, 1.0, false), coverage.y);
    }
    if (coverage.x > 0.0) {
        let weight = select(coverage.x, 1.0, coverage.x != coverage.x * coverage.y);
        visibility = mix(visibility, shadowCompare(near.xy, near.z, 0.0, false), weight);
    }
    return visibility;
}

fn primaryVisibility(position: vec3f, baked: f32) -> f32 {
    let index = material.lightDiffuse.w;
    if (index == 0.0) { return baked; }

    let world = vec4f(position, 1.0);
    if (material.lightPosition.w == 0.0) {
        // TU1.14 0x366630 admits directional lights aligned to the stage sun.
        if (dot(material.lightPosition.xyz, frame.shadowDirection.xyz) > 0.9999) {
            return sunVisibility(world, baked);
        }
        return baked;
    }

    for (var slot = 0u; slot < 4u; slot++) {
        if (frame.spotIndices[slot] == index) {
            let projected = frame.spotLookup[slot] * world;
            if (projected.w <= 0.0) { return baked; }
            let coord = projected.xyz / projected.w;
            let visibility = shadowCompare(coord.xy, coord.z, f32(slot), true);
            return mix(baked, visibility, frame.spotFade[slot]);
        }
    }
    return baked;
}

fn shade(v: Varyings, response: SurfaceResponse) -> vec3f {
    let albedo = response.color.rgb;
    let normal = unit(v.normal + response.xy.x * v.tangent + response.xy.y * v.binormal);
    if (material.options.z == 0.0) { return albedo; }
    let dynamicDiffuse = fxIrradiance(v.position, normal);
    if (material.options.z == 1.0) {
        return albedo * (dynamicDiffuse + frame.ambient.rgb + frame.sunDiffuse.rgb * saturate(dot(normal, frame.sunDirection.xyz)));
    }

    let baked = bakedLighting(v, response.xy, normal);
    var light = material.lightPosition.xyz;
    var visibility = vec3f(primaryVisibility(v.position, baked.a));
    if (material.lightPosition.w > 0.0) {
        let delta = light - v.position;
        light = unit(delta);
        visibility *= localAttenuation(light, length(delta));
    }
    let diffuse = select(saturate(dot(normal, light)), 1.0, material.options.z == 4.0);
    let lit = albedo * (dynamicDiffuse + baked.rgb + visibility * diffuse * material.lightDiffuse.rgb);
    if (!bound(10u)) { return lit; }

    // lm_sun_r0c0n0s0 and lp_sun_r0c0n0s0 sample probe 1 in game axes.
    let incident = unit(v.position - frame.camera.xyz);
    let reflected = reflect(incident, normal);
    let env = response.environment;
    let grazing = 1.0 - saturate(abs(dot(normal, incident)));
    let fresnel = mix(env.x, env.y, pow(max(grazing, 0.000001), env.z));
    var radiance = vec3f(0.0);
    if (bound(13u)) {
        let lod = 6.0 - 8.0 * response.gloss;
        let texel = textureSampleLevel(reflectionProbe, reflectionSampler, gameDirection(reflected), lod);
        let probe = remap(texel, material.swizzle[13]).rgb;
        radiance = probe * probe;
    }
    let exponent = exp2(6.5 * response.gloss * 1.4429436) + 7.0;
    let highlight = saturate(exp2((dot(reflected, light) - 0.99924994) * exponent * 1.4429436));
    radiance += visibility * highlight * material.lightSpecular.rgb;
    return lit + response.specular * fresnel * radiance;
}

fn testCoverage(alpha: f32) {
    let alphaTest = material.options.y;
    let threshold = 128.0 / 255.0;
    if ((alphaTest == 1.0 && alpha <= 0.0) ||
        (alphaTest == 2.0 && alpha >= threshold) ||
        (alphaTest == 3.0 && alpha < threshold)) {
        discard;
    }
}

@fragment fn surfaceFragment(v: Varyings) -> @location(0) vec4f {
    let count = material.options.x;
    let channels = material.blendComponents;
    var response: SurfaceResponse;
    var base = sampleMap(color0, sampler0, v.uv0, 0u);
    if (any(material.modulation.xyz != vec3f(0.0))) { base *= v.weights; }
    response.color = colorInput(base, 0u);
    let program = material.modulation.w;
    let encode = material.options.w != 0.0;
    if (program >= 2.0) {
        // mul attenuates the destination. mul_fog restores only the obscured
        // fog contribution in a second screen-blended draw. Both use ATTR3.a.
        let loss = (1.0 - response.color.rgb) * v.weights.a;
        var rgb = 1.0 - loss;
        if (program == 3.0) { rgb = loss * fogColor(vec3f(0.0), v.position, true, 1.0); }
        if (encode) { rgb = packSrgb(rgb); }
        return vec4f(rgb, 1.0);
    }
    if (bound(7u)) {
        response.xy = slope(sampleMap(normalMap, normalSampler, v.uv0, 7u).ag);
    }
    if (bound(10u)) {
        let spec = sampleMap(specularMap, specularSampler, v.uv0, 10u);
        response.specular = spec.rgb * spec.rgb;
        response.gloss = spec.a;
        response.environment = material.environment[0].xyz;
    }
    if (count > 1.0) {
        let layer = colorInput(sampleMap(color1, sampler1, v.uv1, 1u), 1u);
        let control = layerControl(v.weights, channels.x);
        response = blendLayer(response, layer, control, 1u);
        if (bound(8u)) {
            let xy = transformSlope(sampleMap(normal1, normalSampler1, v.uv1, 8u).ag, v.transform1);
            response.xy = mix(response.xy, xy, layer.a * control);
        }
        if (bound(11u)) {
            let spec = sampleMap(specular1, specularSampler1, v.uv1, 11u);
            response = blendSpecular(response, spec, material.environment[1].xyz, control, layer.a * control);
        }
    }
    if (count > 2.0) {
        let layer = colorInput(sampleMap(color2, sampler2, v.uv2, 2u), 2u);
        let control = layerControl(v.weights, channels.y);
        response = blendLayer(response, layer, control, 2u);
        if (bound(9u)) {
            let xy = transformSlope(sampleMap(normal2, normalSampler2, v.uv2, 9u).ag, v.transform2);
            response.xy = mix(response.xy, xy, layer.a * control);
        }
        if (bound(12u)) {
            let spec = sampleMap(specular2, specularSampler2, v.uv2, 12u);
            response = blendSpecular(response, spec, material.environment[2].xyz, control, layer.a * control);
        }
    }
    if (count > 3.0) {
        let layer = colorInput(sampleMap(color3, sampler3, v.uv3, 3u), 3u);
        let control = layerControl(v.weights, channels.z);
        response = blendLayer(response, layer, control, 3u);
    }
    if (count > 4.0) {
        response = blendLayer(response, colorInput(sampleMap(color4, sampler4, v.uv4, 4u), 4u), layerControl(v.weights, channels.w), 4u);
    }

    let color = response.color;
    let shaded = shade(v, response);
    testCoverage(color.a);
    let additive = program == 1.0;
    var rgb = fogColor(shaded, v.position, encode, select(1.0, color.a, additive));
    if (additive) { rgb *= color.a * color.a; }
    if (encode) { rgb = packSrgb(rgb); }
    if (material.transfer.x != 0.0) { rgb *= color.a; }
    return vec4<f32>(rgb, color.a);
}

struct SimpleVertex {
    @builtin(position) clip: vec4<f32>,
    @location(0) value: vec3<f32>,
}

@vertex fn skyVertex(@location(0) position: vec3<f32>) -> SimpleVertex {
    // wc_sky uses the eye-relative World0 direction for both TEX0 and projection.
    let direction = gameDirection(position - frame.camera.xyz);
    let clip = frame.gameViewProjection * vec4f(direction, 0.0);
    return SimpleVertex(clip.xyww, direction);
}

@fragment fn skyFragment(v: SimpleVertex) -> @location(0) vec4<f32> {
    return textureSample(sky, skySampler, normalize(v.value));
}

@vertex fn solidVertex(@location(0) position: vec3<f32>, @location(1) rgb: vec3<f32>) -> SimpleVertex {
    return SimpleVertex(frame.viewProjection * vec4<f32>(position, 1.0), rgb);
}

@fragment fn solidFragment(v: SimpleVertex) -> @location(0) vec4<f32> {
    return vec4<f32>(v.value, 1.0);
}
