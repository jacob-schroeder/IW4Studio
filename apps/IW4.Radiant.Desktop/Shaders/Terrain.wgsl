// Both overlays use the source UV grid, independent sampler and painted alpha.
// A negative tint.w denotes a multiply layer. Zero denotes an absent layer.
fn terrain_layer(input: Fragment, basis: mat3x3f, response: SurfaceResponse,
    uv: vec2f, control: f32, slot: f32, tint: vec4f, environment: vec4f,
    color_map: texture_2d<f32>, color_filter: sampler,
    normals: texture_2d<f32>, normal_filter: sampler,
    specular: texture_2d<f32>, specular_filter: sampler) -> SurfaceResponse {
    let layer = albedo(textureSample(color_map, color_filter, uv), tint.rgb);
    var result = blendLayer(response, layer, control, tint.w < 0.0);
    let coverage = saturate(layer.a * control);
    if ((u32(environment.w) & 1u) != 0u) {
        let encoded = textureSample(normals, normal_filter, uv).ag;
        var xy = select(encoded * 2.0 - 1.0, slope(encoded), draw.compiled.w > 0.5);
        if (draw.overlay_detail.z == slot) {
            xy += textureSample(overlay_detail, overlay_detail_sampler, uv * draw.overlay_detail.xy).ag * 2.0 - 1.0;
        }
        let axes = surface_frame(input, basis[2], uv);
        let offset = axes[0] * xy.x + axes[1] * xy.y;
        result.xy = mix(result.xy, vec2f(dot(offset, basis[0]), dot(offset, basis[1])), coverage);
    }
    if ((u32(environment.w) & 2u) != 0u) {
        let texel = textureSample(specular, specular_filter, uv);
        result = blendSpecular(result, texel, environment.xyz, control, coverage);
    }
    return result;
}

@fragment
fn terrain_fs(input: Fragment, @builtin(front_facing) front: bool) -> @location(0) vec4f {
    let geometric = normalize(select(-input.normal, input.normal, front));
    let basis = surface_frame(input, geometric, input.uv);
    let base = base_response(input, textureSample(image, image_sampler, input.uv));
    var surface = terrain_layer(input, basis, base, input.overlay_uvs.xy, input.color.g, 1.0,
        draw.overlay_tint1, draw.overlay_environment1,
        overlay_color1, overlay_color1_sampler, overlay_normal1, overlay_normal1_sampler,
        overlay_specular1, overlay_specular1_sampler);
    if (draw.overlay_tint2.w != 0.0) {
        surface = terrain_layer(input, basis, surface, input.overlay_uvs.zw, input.color.b, 2.0,
            draw.overlay_tint2, draw.overlay_environment2,
            overlay_color2, overlay_color2_sampler, overlay_normal2, overlay_normal2_sampler,
            overlay_specular2, overlay_specular2_sampler);
    }
    return shade_surface(input, basis, surface);
}
