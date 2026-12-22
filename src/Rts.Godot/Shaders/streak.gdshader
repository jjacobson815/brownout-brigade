// Tracers and sparks: a bright core that tapers toward the tail.
shader_type spatial;
render_mode unshaded, blend_add, depth_draw_never, cull_disabled, shadows_disabled;

void fragment() {
	float across = 1.0 - abs(UV.x * 2.0 - 1.0);
	float along = smoothstep(1.0, 0.25, UV.y) * smoothstep(0.0, 0.08, UV.y);
	ALBEDO = COLOR.rgb;
	ALPHA = smoothstep(0.0, 0.7, across) * along * COLOR.a;
}
