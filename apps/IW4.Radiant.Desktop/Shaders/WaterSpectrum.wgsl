@group(0) @binding(0) var source: texture_2d<f32>;
@group(0) @binding(1) var<uniform> parameters: vec4f;

const tau = 6.283185307179586;

// WaterFrequenciesAtTime uses a quantized 1024-entry table and a +255 real phase.
@fragment fn evolve(input: VertexOutput) -> @location(0) vec2f {
    let frequency = textureLoad(source, vec2i(input.position.xy), 0).xyz;
    if (frequency.z == 0.0) { return vec2f(0.0); }
    let phase = i32(trunc(frequency.z * (parameters.x * 162.9746551513672))) & 1023;
    let angles = vec2f(vec2i((phase + 255) & 1023, phase)) * (tau / 1024.0);
    return frequency.xy * sin(angles);
}

// One radix-2 stage. The first stage on each axis also permutes the input.
@fragment fn transform(input: VertexOutput) -> @location(0) vec2f {
    let pixel = vec2u(input.position.xy);
    let axis = u32(parameters.x);
    let span = u32(parameters.y);
    let halfSpan = span >> 1u;
    let offset = pixel[axis] % span;
    var even = pixel;
    var odd = pixel;
    even[axis] = pixel[axis] - offset + offset % halfSpan;
    odd[axis] = even[axis] + halfSpan;
    if (span == 2u) {
        let shift = u32(parameters.z);
        even[axis] = reverseBits(even[axis]) >> shift;
        odd[axis] = reverseBits(odd[axis]) >> shift;
    }
    let a = textureLoad(source, vec2i(even), 0).xy;
    let b = textureLoad(source, vec2i(odd), 0).xy;
    let angle = tau * f32(offset % halfSpan) / f32(span);
    let rotated = vec2f(b.x * cos(angle) - b.y * sin(angle), b.x * sin(angle) + b.y * cos(angle));
    return select(a - rotated, a + rotated, offset < halfSpan);
}

@fragment fn luminance(input: VertexOutput) -> @location(0) f32 {
    let size = f32(textureDimensions(source).x);
    let amplitude = textureLoad(source, vec2i(input.position.xy), 0).xy;
    return floor(saturate(length(amplitude) / (size * size)) * 255.9989929199219) / 255.0;
}

@fragment fn downsample(input: VertexOutput) -> @location(0) f32 {
    let p = vec2i(input.position.xy) * 2;
    return 0.25 * (textureLoad(source, p, 0).x + textureLoad(source, p + vec2i(1, 0), 0).x +
        textureLoad(source, p + vec2i(0, 1), 0).x + textureLoad(source, p + vec2i(1, 1), 0).x);
}
