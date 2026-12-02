shader_type canvas_item;

varying vec4 tint;
// 0: playfield resampling, 1: library cover with a soft fill, 2: focused cover backlight.
uniform int tile_effect = 0;

void vertex() {
    tint = COLOR;
}

// Godot cannot pass the built-in TEXTURE to a function, so this returns the UV to sample instead.
vec2 crisp_uv(vec2 uv, vec2 pixel_size) {
    vec2 texel = uv / pixel_size;
    vec2 footprint = clamp(fwidth(texel), vec2(0.001), vec2(1.0));
    vec2 center = floor(texel) + 0.5;
    vec2 offset = texel - center;
    // Magnify with crisp texel interiors and blend only where an output pixel crosses an edge.
    vec2 blend = sign(offset) * max(abs(offset) - 0.5 + 0.5 * footprint, vec2(0.0)) / footprint;
    return (center + blend) * pixel_size;
}

void fragment() {
    if (tile_effect == 0) {
        // Keep the original gradients so minification samples the right mip levels.
        COLOR = tint * textureGrad(TEXTURE, crisp_uv(UV, TEXTURE_PIXEL_SIZE), dFdx(UV), dFdy(UV));
    } else {
        vec2 viewport_pixels = 1.0 / max(fwidth(UV), vec2(0.0001));
        float target_aspect = viewport_pixels.x / viewport_pixels.y;
        float source_aspect = TEXTURE_PIXEL_SIZE.y / TEXTURE_PIXEL_SIZE.x;
        float ratio = target_aspect / source_aspect;
        vec2 scale_to_cover = min(vec2(ratio, 1.0 / ratio), vec2(1.0));
        vec2 centered = UV - 0.5;
        bool wide_cover = target_aspect >= 1.0 && source_aspect >= 1.0;
        vec2 cover_center = vec2(0.5, wide_cover ? mix(0.3, 0.5, scale_to_cover.y) : 0.5);
        vec2 fill_uv = centered * scale_to_cover + cover_center;
        float blur_mip = max(0.0, log2(1.0 / (18.0 * min(TEXTURE_PIXEL_SIZE.x, TEXTURE_PIXEL_SIZE.y))));
        vec3 soft = textureLod(TEXTURE, fill_uv, blur_mip).rgb;
        float luma = dot(soft, vec3(0.2126, 0.7152, 0.0722));
        if (tile_effect == 2) {
            // Fade out around all four edges while keeping each edge's own cover colours.
            vec2 extent = viewport_pixels * 0.5 - vec2(2.0);
            vec2 corner = abs(centered * viewport_pixels) - extent + vec2(20.0);
            float distance = length(max(corner, vec2(0.0))) + min(max(corner.x, corner.y), 0.0) - 20.0;
            float fade = smoothstep(0.0, 22.0, -distance);
            COLOR = tint * vec4(mix(vec3(luma), soft, 1.6), 0.55 * fade);
        } else {
            // Same-orientation art fills the tile. The opposite orientation preserves the whole picture.
            vec2 scale_to_fit = max(vec2(ratio, 1.0 / ratio), vec2(1.0));
            bool matching_orientation = wide_cover || (target_aspect < 1.0 && source_aspect < 1.0);
            vec2 art_uv = matching_orientation ? fill_uv : centered * scale_to_fit + 0.5;
            vec4 art = textureGrad(TEXTURE, crisp_uv(art_uv, TEXTURE_PIXEL_SIZE), dFdx(art_uv), dFdy(art_uv));
            vec2 edges = min(art_uv, 1.0 - art_uv);
            float inside = step(0.0, min(edges.x, edges.y));
            vec2 corner = max(vec2(5.0) - min(UV, 1.0 - UV) * viewport_pixels, vec2(0.0));
            float rounded = 1.0 - smoothstep(4.0, 5.0, length(corner));
            COLOR = tint * vec4(mix(mix(vec3(luma), soft, 1.3) * 0.55, art.rgb, inside * art.a), rounded);
        }
    }
}
