shader_type canvas_item;
render_mode unshaded;

uniform sampler2D plane_u : filter_nearest, repeat_disable;
uniform sampler2D plane_v : filter_nearest, repeat_disable;
uniform bool bt709;
uniform bool full_range;

void fragment() {
	float y = texture(TEXTURE, UV).r;
	float u = texture(plane_u, UV).r - 128.0 / 255.0;
	float v = texture(plane_v, UV).r - 128.0 / 255.0;
	if (!full_range) {
		y = (y - 16.0 / 255.0) * (255.0 / 219.0);
		u *= 255.0 / 224.0;
		v *= 255.0 / 224.0;
	}
	vec3 rgb = bt709
		? vec3(y + 1.5748 * v, y - 0.187324 * u - 0.468124 * v, y + 1.8556 * u)
		: vec3(y + 1.4020 * v, y - 0.344136 * u - 0.714136 * v, y + 1.7720 * u);
	COLOR = vec4(clamp(rgb, 0.0, 1.0), 1.0);
}
