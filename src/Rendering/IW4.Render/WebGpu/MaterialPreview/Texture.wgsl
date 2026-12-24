struct PreviewParameters {
    sizing: vec4f,
    volume: vec4f,
    camera: vec4f,
    swizzle: vec4f,
}

@group(0) @binding(0) var<uniform> parameters: PreviewParameters;
@group(0) @binding(1) var previewSampler: sampler;
@group(0) @binding(2) var texture2d: texture_2d<f32>;
@group(0) @binding(3) var textureCube: texture_cube<f32>;
@group(0) @binding(4) var textureVolume: texture_3d<f32>;

fn rotateX(value: vec3f, angle: f32) -> vec3f {
    let sine = sin(angle);
    let cosine = cos(angle);
    return vec3f(value.x, cosine * value.y - sine * value.z,
        sine * value.y + cosine * value.z);
}

fn rotateY(value: vec3f, angle: f32) -> vec3f {
    let sine = sin(angle);
    let cosine = cos(angle);
    return vec3f(cosine * value.x + sine * value.z, value.y,
        -sine * value.x + cosine * value.z);
}

@fragment
fn fragment2d(input: VertexOutput) -> @location(0) vec4f {
    let background = checkerboard(input.position.xy, 16.0, 0.40, 0.56);
    let viewport = parameters.sizing.xy;
    let textureSize = parameters.sizing.zw;
    let fit = min(viewport.x / textureSize.x, viewport.y / textureSize.y);
    let displaySize = max(textureSize * fit * parameters.camera.z, vec2f(1.0));
    let pixelOffset = (input.uv - vec2f(0.5)) * viewport;
    let coordinates = pixelOffset / displaySize + vec2f(0.5);
    if (any(coordinates < vec2f(0.0)) || any(coordinates > vec2f(1.0))) {
        return vec4f(background, 1.0);
    }
    let sampleColor = remap(textureSampleLevel(
        texture2d, previewSampler, coordinates, parameters.volume.w), parameters.swizzle);
    return vec4f(mix(background, sampleColor.rgb, sampleColor.a), 1.0);
}

@fragment
fn fragmentCube(input: VertexOutput) -> @location(0) vec4f {
    let screen = input.uv * 2.0 - vec2f(1.0);
    let aspect = parameters.sizing.x / parameters.sizing.y;
    var ray = normalize(vec3f(
        screen.x * aspect, screen.y, 1.35 * parameters.camera.z));
    ray = rotateY(rotateX(ray, parameters.camera.y), parameters.camera.x);
    let sampleColor = remap(textureSampleLevel(
        textureCube, previewSampler, ray, parameters.volume.w), parameters.swizzle);
    let background = checkerboard(input.position.xy, 16.0, 0.40, 0.56);
    return vec4f(mix(background, sampleColor.rgb, sampleColor.a), 1.0);
}

fn inverseComponent(value: f32) -> f32 {
    if (abs(value) >= 0.000001) {
        return 1.0 / value;
    }
    if (value < 0.0) {
        return -1000000.0;
    }
    return 1000000.0;
}

@fragment
fn fragmentVolume(input: VertexOutput) -> @location(0) vec4f {
    let background = checkerboard(input.position.xy, 16.0, 0.40, 0.56);
    let screen = input.uv * 2.0 - vec2f(1.0);
    let aspect = parameters.sizing.x / parameters.sizing.y;
    let cameraDistance = 0.65 + 1.6 / parameters.camera.z;
    let rayOrigin = rotateY(rotateX(
        vec3f(0.0, 0.0, -cameraDistance), parameters.camera.y), parameters.camera.x);
    var rayDirection = normalize(vec3f(screen.x * aspect, screen.y, 1.6));
    rayDirection = rotateY(rotateX(rayDirection, parameters.camera.y), parameters.camera.x);
    let halfExtent = parameters.volume.xyz;
    let inverseRay = vec3f(
        inverseComponent(rayDirection.x),
        inverseComponent(rayDirection.y),
        inverseComponent(rayDirection.z));
    let firstPlane = (-halfExtent - rayOrigin) * inverseRay;
    let secondPlane = (halfExtent - rayOrigin) * inverseRay;
    let nearPlane = min(firstPlane, secondPlane);
    let farPlane = max(firstPlane, secondPlane);
    let entry = max(max(max(nearPlane.x, nearPlane.y), nearPlane.z), 0.0);
    let exit = min(min(farPlane.x, farPlane.y), farPlane.z);
    if (exit <= entry) {
        return vec4f(background, 1.0);
    }

    let stepCount = i32(parameters.camera.w);
    let interval = (exit - entry) / f32(stepCount);
    var accumulated = vec4f(0.0);
    for (var step = 0; step < 256; step = step + 1) {
        if (step >= stepCount || accumulated.a >= 0.995) {
            break;
        }
        let distance = entry + (f32(step) + 0.5) * interval;
        let position = rayOrigin + rayDirection * distance;
        let coordinates = position / (halfExtent * 2.0) + vec3f(0.5);
        let sampleColor = remap(textureSampleLevel(
            textureVolume, previewSampler, coordinates, parameters.volume.w), parameters.swizzle);
        let opacity = 1.0 - exp(-clamp(sampleColor.a, 0.0, 1.0) *
            6.0 / f32(stepCount));
        accumulated = vec4f(
            accumulated.rgb + (1.0 - accumulated.a) * sampleColor.rgb * opacity,
            accumulated.a + (1.0 - accumulated.a) * opacity);
    }
    return vec4f(accumulated.rgb + background * (1.0 - accumulated.a), 1.0);
}
