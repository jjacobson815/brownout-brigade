// Glowing puffs: muzzle flashes, fireballs, engine exhaust. Premultiplied, so dense fire covers what is behind it and keeps
// its colour instead of adding up to white. The instance colour may exceed 1 to bloom.
shader_type spatial;
render_mode unshaded, blend_premul_alpha, depth_draw_never, cull_disabled, shadows_disabled;

#include "noise.gdshaderinc"

void fragment() {
	vec2 p = UV * 2.0 - 1.0;
	float lump = fbm(p * 2.4 + 7.0);
	float edge = length(p) + (lump - 0.5) * 0.95;
	float body = smoothstep(0.92, 0.3, edge);
	float heat = smoothstep(0.75, 0.1, edge + (lump - 0.5) * 0.5);
	vec3 rim = COLOR.rgb * vec3(0.5, 0.2, 0.1);
	ALBEDO = mix(rim, COLOR.rgb, heat) * body * COLOR.a;
	ALPHA = body * COLOR.a * 0.8;
}
