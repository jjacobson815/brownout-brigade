// Expanding shockwave on the ground.
shader_type spatial;
render_mode unshaded, blend_add, depth_draw_never, cull_disabled, shadows_disabled;

void fragment() {
	float r = length(UV * 2.0 - 1.0);
	float ring = smoothstep(0.62, 0.9, r) * smoothstep(1.0, 0.93, r);
	ALBEDO = COLOR.rgb;
	ALPHA = ring * COLOR.a;
}
