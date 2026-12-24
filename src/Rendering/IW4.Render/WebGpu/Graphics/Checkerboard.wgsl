fn checkerboard(position: vec2f, size: f32, dark: f32, light: f32) -> vec3f {
    let cell = floor(position / size);
    let alternate = f32(i32(cell.x + cell.y) & 1);
    return mix(vec3f(dark), vec3f(light), alternate);
}
