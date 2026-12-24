fn wave_height(uv: vec2f) -> f32 {
    return textureSample(wave_image, wave_sampler, uv).r +
        0.60009766 * textureSample(wave_image, wave_sampler, uv * 3.7).r +
        0.36010742 * textureSample(wave_image, wave_sampler, uv * 13.69).r;
}

// Matches ocean-surface.cginc's shore and crest coverage from xoxor4d/cod4-shader-ocean.
fn ocean_foam(input: Fragment, front: bool) -> f32 {
    let wind = draw.water_shape.xy;
    let position = input.world.xy / 128.0;
    let time = frame.water_time.x;
    let first = textureSample(foam_image, wave_sampler, position + time * 0.035 * wind).a;
    let second = textureSample(foam_image, wave_sampler,
        position * -0.5 + time * 0.021 * vec2f(-wind.y, wind.x)).a;
    let depth = input.water_depth;
    let shore = 1.0 - smoothstep(0.08 + first * 0.16, 0.55 + second * 0.45, depth);
    let shoreFoam = saturate((first + second * 4.5) * 0.55) * shore;
    let crestFoam = smoothstep(0.38, 0.8, input.crest) * saturate(first + second * 0.5) * 0.35;
    return select(0.0, min(shoreFoam + crestFoam, 0.9) * smoothstep(0.0, 0.16, depth), front);
}

fn water_color(input: Fragment, front: bool) -> vec4f {
    let view = normalize(input.world - frame.eye_fog_start.xyz);
    let q = input.uv + view.xy * (0.5 - textureSample(wave_image, wave_sampler, input.uv * 0.5).r) * 0.0234375;
    let center = wave_height(q);
    let delta = vec2f(wave_height(q + vec2f(0.00390625, 0.0)),
        wave_height(q + vec2f(0.0, 0.00390625))) - center;
    let ocean = draw.water_shape.z > 0.0;
    let side = select(-1.0, 1.0, front);
    let normal = normalize(vec3f(delta * select(1.0, 4.0, ocean) - input.slope, 1.0)) * side;
    var direction = reflect(view, normal);
    direction.z = abs(direction.z) * side;
    // A live camera renders each cubemap face into a top-left-origin target.
    // Flip the face's vertical coordinate without reversing triangle winding.
    if (draw.material.z > 0.5) {
        if (abs(direction.y) > max(abs(direction.x), abs(direction.z))) {
            direction.z = -direction.z;
        } else {
            direction.y = -direction.y;
        }
    }
    let sample = textureSample(sky_image, sky_sampler, direction).rgb;
    let reflected = sample * sample;
    let facing = saturate(1.0 - abs(dot(view, normal)));
    let fresnel = saturate(mix(draw.environment.x, draw.environment.y, pow(facing, draw.environment.z)));
    var color: vec3f;
    var alpha: f32;
    if (ocean) {
        let foam = ocean_foam(input, front);
        let opacity = 1.0 - exp2(-max(input.water_depth, 0.0) * 0.55);
        alpha = select(1.0, opacity + foam * (1.0 - opacity), front);
        let body = draw.water_color.rgb * mix(0.65, 1.0, opacity);
        color = mix(mix(body, reflected, fresnel), vec3f(0.83, 0.89, 0.87), foam / max(alpha, 0.0001));
        if (front && frame.sun_color.w > 0.5) {
            let halfVector = normalize(frame.sun_direction.xyz - view);
            let specular = pow(saturate(dot(normal, halfVector)), 96.0) * (1.0 - foam);
            color += frame.sun_color.rgb * specular * 0.45;
        }
    } else {
        let distance = saturate(input.color.a);
        let shore = 1.0 - smoothstep(0.0, 1.0, distance);
        let breakup = saturate((abs(normal.x) + abs(normal.y)) * 8.0 + 0.15);
        let foam = select(0.0, shore * shore * breakup * 0.65, front);
        color = mix(mix(abs(normal.z) * draw.water_color.rgb, reflected, fresnel), vec3f(0.72, 0.8, 0.78), foam);
        alpha = select(1.0, 1.0 - shore * (1.0 - foam), front);
    }
    if (alpha < 1.0 / 255.0 || !passesAlphaTest(alpha, draw.flags.z)) { discard; }
    let rgb = preview_fog(sqrt(saturate(color)), input.world);
    return vec4f(select(rgb, rgb * alpha, draw.material.y > 0.5), alpha);
}
