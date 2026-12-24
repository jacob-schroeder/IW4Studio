fn remap(color: vec4<f32>, selectors: vec4<f32>) -> vec4<f32> {
    if (all(selectors == vec4f(2.0, 3.0, 4.0, 5.0))) { return color; }
    // RsxTextureSwizzleSource is ordered zero, one, red, green, blue, alpha.
    var source = array<f32, 6>(0.0, 1.0, color.r, color.g, color.b, color.a);
    let index = vec4<u32>(selectors);
    return vec4<f32>(source[index.r], source[index.g], source[index.b], source[index.a]);
}

fn packSrgb(rgb: vec3f) -> vec3f {
    let high = 1.055 * pow(max(rgb, vec3f(0.0)), vec3f(1.0 / 2.4)) - 0.055;
    return saturate(select(high, 12.92 * rgb, rgb < vec3f(0.0031308)));
}

const depth24Max = 16777215.0;
fn depth24(value: f32) -> f32 {
    return round(saturate(value) * depth24Max) / depth24Max;
}
