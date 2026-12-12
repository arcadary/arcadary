shader_type canvas_item;
render_mode unshaded;

uniform bool soft = false;

void fragment() {
    vec2 pixels = 1.0 / max(fwidth(UV), vec2(0.0001));
    float ratio = (pixels.x / pixels.y) * (TEXTURE_PIXEL_SIZE.x / TEXTURE_PIXEL_SIZE.y);
    // Crop the printed border. Keep the higher part of the landscape above the actions.
    vec2 crop = min(vec2(ratio, 1.0 / ratio), vec2(1.0));
    vec2 uv = (UV - 0.5) * crop / (soft ? 1.25 : 1.06) + vec2(0.5, 0.4 + 0.1 * crop.y);
    vec3 art = texture(TEXTURE, uv).rgb;
    if (soft) {
        float mip = max(0.0, log2(1.0 / (24.0 * min(TEXTURE_PIXEL_SIZE.x, TEXTURE_PIXEL_SIZE.y))));
        art = textureLod(TEXTURE, uv, mip).rgb * 0.55;
    }
    float horizontal = mix(0.35, 1.0, min(1.0, UV.x / 0.76));
    float vertical = 0.9 * (1.0 - smoothstep(0.28, 1.0, UV.y));
    COLOR = vec4(mix(vec3(0.063, 0.063, 0.09), art, horizontal * vertical), 1.0);
}
