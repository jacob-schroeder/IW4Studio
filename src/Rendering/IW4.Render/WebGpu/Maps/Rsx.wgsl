struct RsxVaryings {
    @invariant @builtin(position) position: vec4f,
    @location(0) color0: vec4f,
    @location(1) color1: vec4f,
    @location(2) texcoord0: vec4f,
    @location(3) texcoord1: vec4f,
    @location(4) texcoord2: vec4f,
    @location(5) texcoord3: vec4f,
    @location(6) texcoord4: vec4f,
    @location(7) texcoord5: vec4f,
    @location(8) texcoord6: vec4f,
    @location(9) texcoord7: vec4f,
    @location(10) @interpolate(flat) cloudColor: vec4f,
    @location(11) fxPosition: vec3f,
    @location(12) fxNormal: vec3f,
}

struct RsxMaterial {
    vertex: array<vec4f, 64>,
    pixel: array<vec4f, 64>,
    code: array<vec4f, 75>,
    swizzle: array<vec4f, 16>,
    bias: array<vec4f, 4>,
    draw: vec4f, // world input, scene light, sun sampler, spot sampler
}

@group(1) @binding(32) var<uniform> material: RsxMaterial;

fn gameVector(v: vec3f) -> vec3f {
    return vec3f(v.x, -v.z, v.y);
}

fn rsxWorld(x: vec4f, y: vec4f, z: vec4f) -> mat4x4f {
    // World inputs are native XYZ. Brush placements operate on viewer XYZ.
    // XSurface placements already take native local inputs.
    let world = material.draw.x != 0.0;
    let r0 = select(x.xyz, gameVector(x.xyz), world);
    let r1 = select(y.xyz, gameVector(y.xyz), world);
    let r2 = select(z.xyz, gameVector(z.xyz), world);
    let translation = gameVector(vec3f(x.w, y.w, z.w) - frame.instanceOrigin.xyz);
    return mat4x4f(vec4f(r0.x, -r2.x, r1.x, 0.0),
                    vec4f(r0.y, -r2.y, r1.y, 0.0),
                    vec4f(r0.z, -r2.z, r1.z, 0.0), vec4f(translation, 1.0));
}

fn rsxCloudWorld(q: vec4f, placement: vec4f) -> mat4x4f {
    let x = vec3f(1.0, 0.0, 0.0);
    let y = vec3f(0.0, 1.0, 0.0);
    let z = vec3f(0.0, 0.0, 1.0);
    let scale = placement.w;
    return mat4x4f(
        vec4f((x + 2.0 * cross(q.xyz, cross(q.xyz, x) + q.w * x)) * scale, 0.0),
        vec4f((y + 2.0 * cross(q.xyz, cross(q.xyz, y) + q.w * y)) * scale, 0.0),
        vec4f((z + 2.0 * cross(q.xyz, cross(q.xyz, z) + q.w * z)) * scale, 0.0),
        vec4f(placement.xyz - gameVector(frame.camera.xyz), 1.0));
}

fn rsxOutdoorLookup(world: mat4x4f) -> mat4x4f {
    // rsxWorld produces native game coordinates relative to the eye. Restore
    // the native eye before applying the world-owned lookup matrix.
    let eye = gameVector(frame.camera.xyz);
    let native = mat4x4f(vec4f(1.0, 0.0, 0.0, 0.0),
                         vec4f(0.0, 1.0, 0.0, 0.0),
                         vec4f(0.0, 0.0, 1.0, 0.0),
                         vec4f(eye, 1.0));
    return frame.outdoorLookup * native * world;
}

// 0x259690 scales the cofactors by the reciprocal determinant. Keep the
// cofactor columns for inverse-transpose rows, including scaled placements.
fn rsxInverseTranspose(m: mat4x4f) -> mat4x4f {
    let a = m[0].xyz;
    let b = m[1].xyz;
    let c = m[2].xyz;
    let d = m[3].xyz;
    let ab = cross(a, b);
    let cd = cross(c, d);
    let u = a * m[1].w - b * m[0].w;
    let v = c * m[3].w - d * m[2].w;
    let det = dot(ab, v) + dot(cd, u);
    if (det == 0.0) { return mat4x4f(); }
    return mat4x4f(
        vec4f(cross(b, v) + cd * m[1].w, -dot(b, cd)),
        vec4f(cross(v, a) - cd * m[0].w,  dot(a, cd)),
        vec4f(cross(d, u) + ab * m[3].w, -dot(d, ab)),
        vec4f(cross(u, c) - ab * m[2].w,  dot(c, ab))
    ) * (1.0 / det);
}

fn rsxLightPosition() -> vec4f {
    let p = material.code[0];
    return vec4f(p.xyz - gameVector(frame.camera.xyz), p.w);
}

fn rsxSpotFactors() -> vec4f {
    var fade = 0.0;
    for (var i = 0u; i < 4u; i++) {
        if (frame.spotIndices[i] == material.draw.y) { fade = frame.spotFade[i]; }
    }
    return vec4f(material.code[4].xyz, fade);
}

fn rsxShadowScale() -> vec4f {
    let sun = gameVector(frame.shadowDirection.xyz);
    // TU1.14 0x366630. Suppress both partition weights outside the active stage.
    return select(vec4f(0.0, 0.0, 9.0, 9.0), frame.shadowScale,
                  dot(material.code[0].xyz, sun) > 0.9999);
}

fn rsxShadowLookup() -> mat4x4f {
    var lookup = frame.sunLookup;
    if (material.draw.w >= 0.0) {
        for (var i = 0u; i < 4u; i++) {
            if (frame.spotIndices[i] == material.draw.y) { lookup = frame.spotLookup[i]; }
        }
    }
    // 0x37ABE8 copies the lookup to +0x14A0. The derived row uses the current eye.
    return mat4x4f(lookup[0], -lookup[2], lookup[1], lookup * vec4f(frame.camera.xyz, 1.0));
}

fn rsxShadowUv(unit: u32, uv: vec2f, size: vec2f) -> vec2f {
    // The two native depth images share one WebGPU attachment side by side.
    let sun = f32(unit) == material.draw.z;
    let width = size.y * select(0.25, 0.5, sun);
    let origin = select(size.y * 0.5, 0.0, sun);
    let x = origin + clamp(uv.x * width, 0.5, width - 0.5);
    return vec2f(x / size.x, uv.y);
}

@fragment fn rsxDepth(input: RsxVaryings) -> @location(0) vec4f {
    return vec4f(0.0);
}
