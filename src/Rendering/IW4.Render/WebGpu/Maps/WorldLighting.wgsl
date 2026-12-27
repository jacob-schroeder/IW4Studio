// The recovered lm and lp programs decode AG slopes in tangent space.
fn slope(encoded: vec2f) -> vec2f {
    return encoded * vec2f(4.078125, 4.06640625) - vec2f(2.080078125, 2.064453125);
}

struct SurfaceResponse {
    color: vec4f,
    xy: vec2f,
    specular: vec3f,
    gloss: f32,
    environment: vec3f,
}

fn blendLayer(response: SurfaceResponse, layer: vec4f, control: f32, multiply: bool) -> SurfaceResponse {
    var result = response;
    let base = response.color;
    if (multiply) {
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

fn bakedIrradiance(upper: vec4f, lower: vec4f, xy: vec2f) -> vec3f {
    let local = normalize(vec3f(xy, 1.0));
    let dominant = normalize(vec3f(slope(vec2f(upper.a, lower.a)), 1.0));
    let lighting = upper.rgb * local.z + lower.rgb * saturate(dot(local, dominant));
    return lighting * lighting;
}

fn environmentFresnel(env: vec3f, normal: vec3f, incident: vec3f) -> f32 {
    let grazing = 1.0 - saturate(abs(dot(normal, incident)));
    return mix(env.x, env.y, pow(max(grazing, 0.000001), env.z));
}

fn glossHighlight(gloss: f32, reflected: vec3f, light: vec3f) -> f32 {
    let exponent = exp2(6.5 * gloss * 1.4429436) + 7.0;
    return saturate(exp2((dot(reflected, light) - 0.99924994) * exponent * 1.4429436));
}
