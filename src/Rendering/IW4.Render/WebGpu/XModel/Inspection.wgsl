@fragment fn previewBackground(input: VertexOutput) -> @location(0) vec4f {
    return vec4f(checkerboard(input.position.xy, 20.0, 0.48, 0.58), 1.0);
}

struct InspectionVertex {
    @builtin(position) position: vec4f,
    @location(0) color: vec3f,
}

@vertex fn inspectionVertex(@location(0) position: vec3f, @builtin(instance_index) kind: u32) -> InspectionVertex {
    let color = select(vec3f(0.55, 0.88, 0.22), vec3f(1.0, 0.45, 0.05), kind == 1u);
    return InspectionVertex(frame.viewProjection * vec4f(position, 1.0), color);
}

@fragment fn inspectionColor(input: InspectionVertex) -> @location(0) vec4f {
    return vec4f(input.color, 1.0);
}
