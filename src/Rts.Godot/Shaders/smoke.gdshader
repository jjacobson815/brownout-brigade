// Soft smoke and dust, lit from above so it keeps some volume. Also used flat on the ground for scorch marks.
shader_type spatial;
render_mode unshaded, blend_mix, depth_draw_never, cull_disabled, shadows_disabled;

#include "noise.gdshaderinc"

uniform float lighting = 0.45;

void fragment() {
	vec2 p = UV * 2.0 - 1.0;
	float edge = length(p) + (fbm(p * 1.9 + 3.0) - 0.5) * 0.9;
	float lump = fbm(p * 2.6 + 11.0);
	ALBEDO = COLOR.rgb * (1.0 - lighting * 0.5 + lighting * (lump - p.y * 0.35));
	ALPHA = smoothstep(0.95, 0.25, edge) * COLOR.a;
}
