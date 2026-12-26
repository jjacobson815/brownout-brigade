// Soft smoke and dust, lit from above so it keeps some volume. Also used flat on the ground for scorch marks.
shader_type spatial;
render_mode unshaded, blend_mix, depth_draw_never, cull_disabled, shadows_disabled;

#include "noise.gdshaderinc"

// Set for marks on the ground, which end where the map does. Smoke in the air drifts past it.
uniform vec2 map_size = vec2(0.0);
uniform float lighting = 0.45;
// Pre-baked 2D puff mask/lump LUT (R = alpha mask, G = lump) to avoid per-fragment fbm() overdraw.
uniform sampler2D puff_lut : filter_linear, repeat_disable;
uniform bool use_lut = false;

void fragment() {
	if (map_size.x > 0.0) {
		vec2 ground = (INV_VIEW_MATRIX * vec4(VERTEX, 1.0)).xz;
		if (any(lessThan(ground, vec2(0.0))) || any(greaterThan(ground, map_size))) {
			discard;
		}
	}
	vec2 p = UV * 2.0 - 1.0;
	float mask;
	float lump;
	if (use_lut) {
		vec2 s = texture(puff_lut, UV).rg;
		mask = s.r;
		lump = s.g;
	} else {
		float edge = length(p) + (fbm(p * 1.9 + 3.0) - 0.5) * 0.9;
		lump = fbm(p * 2.6 + 11.0);
		mask = smoothstep(0.95, 0.25, edge);
	}
	if (mask <= 0.004) {
		discard;
	}
	ALBEDO = COLOR.rgb * (1.0 - lighting * 0.5 + lighting * (lump - p.y * 0.35));
	ALPHA = mask * COLOR.a;
}
