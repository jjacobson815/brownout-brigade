// One soft segment of a contrail.
shader_type spatial;
render_mode unshaded, blend_mix, depth_draw_never, cull_disabled, shadows_disabled;

void fragment() {
	float across = 1.0 - abs(UV.x * 2.0 - 1.0);
	ALBEDO = COLOR.rgb;
	ALPHA = smoothstep(0.0, 0.9, across) * COLOR.a;
}
