// GfxAlphaTest values. A missing test is encoded as zero.
fn passesAlphaTest(alpha: f32, mode: f32) -> bool {
    switch u32(mode) {
        case 1u: { return alpha > 0.0; }
        case 2u: { return alpha < 128.0 / 255.0; }
        case 3u: { return alpha >= 128.0 / 255.0; }
        default: { return true; }
    }
}
