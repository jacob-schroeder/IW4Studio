struct Placement {
    @location(10) row0: vec4<f32>,
    @location(11) row1: vec4<f32>,
    @location(12) row2: vec4<f32>,
}

fn place(rows: Placement, v: vec4<f32>) -> vec3<f32> {
    return vec3<f32>(dot(rows.row0, v), dot(rows.row1, v), dot(rows.row2, v));
}
