shader_type canvas_item;

varying vec4 tint;

void vertex() {
    tint = COLOR;
}

void fragment() {
    vec2 texel = UV / TEXTURE_PIXEL_SIZE;
    vec2 footprint = clamp(fwidth(texel), vec2(0.001), vec2(1.0));
    vec2 center = floor(texel) + 0.5;
    vec2 offset = texel - center;
    // Magnify with crisp texel interiors and blend only where an output pixel crosses an edge.
    vec2 blend = sign(offset) * max(abs(offset) - 0.5 + 0.5 * footprint, vec2(0.0)) / footprint;
    vec2 sample_uv = (center + blend) * TEXTURE_PIXEL_SIZE;
    // Keep the original gradients so minification samples the right mip levels.
    COLOR = tint * textureGrad(TEXTURE, sample_uv, dFdx(UV), dFdy(UV));
}
