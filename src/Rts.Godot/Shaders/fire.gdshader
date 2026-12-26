// Glowing puffs: muzzle flashes, fireballs, engine exhaust. Premultiplied, so dense fire covers what is behind it and keeps
// its colour instead of adding up to white. The instance colour may exceed 1 to bloom.
shader_type spatial;
render_mode unshaded, blend_premul_alpha, depth_draw_never, cull_disabled, shadows_disabled;

#include "noise.gdshaderinc"

uniform sampler2D puff_lut : filter_linear, repeat_disable;
uniform bool use_lut = false;

void fragment() {
	float body;
	float heat;
	if (use_lut) {
		vec2 s = texture(puff_lut, UV).rg;
		body = s.r;
		heat = s.g;
	} else {
		vec2 p = UV * 2.0 - 1.0;
		float lump = fbm(p * 2.4 + 7.0);
		float edge = length(p) + (lump - 0.5) * 0.95;
		body = smoothstep(0.92, 0.3, edge);
		heat = smoothstep(0.75, 0.1, edge + (lump - 0.5) * 0.5);
	}
	if (body <= 0.004) {
		discard;
	}
	vec3 rim = COLOR.rgb * vec3(0.5, 0.2, 0.1);
	ALBEDO = mix(rim, COLOR.rgb, heat) * body * COLOR.a;
	ALPHA = body * COLOR.a * 0.8;
}
