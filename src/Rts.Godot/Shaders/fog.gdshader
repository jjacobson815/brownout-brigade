// Darkens everything drawn so far by what the player knows about the ground there: black where unexplored, dim where
// explored but out of sight. Reads the depth buffer, so models are covered as well as the ground.
shader_type spatial;
render_mode unshaded, blend_mix, depth_draw_never, depth_test_disabled, cull_disabled, shadows_disabled;

#include "noise.gdshaderinc"

uniform sampler2D depth_texture : hint_depth_texture, filter_nearest, repeat_disable;
// R: explored, G: in sight.
uniform sampler2D knowledge : filter_linear, repeat_disable;
uniform vec2 map_size = vec2(64.0);

void vertex() {
	POSITION = vec4(VERTEX.xy * 2.0, 1.0, 1.0);
}

vec3 world_at(vec2 uv, float depth, mat4 inv_projection, mat4 inv_view) {
	// The sampled reverse-Z depth is [0,1] on both backends, but OpenGL
	// Compatibility expects [-1,1] in clip/NDC Z before inverse projection.
#if CURRENT_RENDERER == RENDERER_COMPATIBILITY
	vec3 ndc = vec3(uv, depth) * 2.0 - 1.0;
#else
	vec3 ndc = vec3(uv * 2.0 - 1.0, depth);
#endif
	vec4 view = inv_projection * vec4(ndc, 1.0);
	return (inv_view * vec4(view.xyz / view.w, 1.0)).xyz;
}

void fragment() {
	float depth = texture(depth_texture, SCREEN_UV).r;
	vec3 world = world_at(SCREEN_UV, depth, INV_PROJECTION_MATRIX, INV_VIEW_MATRIX);
	if (world.y < -1.0) {
		// Past the edge of the map. With MSAA a pixel on the edge can still show some ground, so look one pixel around.
		vec2 px = 1.0 / VIEWPORT_SIZE;
		depth = max(depth, texture(depth_texture, SCREEN_UV + vec2(px.x, 0.0)).r);
		depth = max(depth, texture(depth_texture, SCREEN_UV - vec2(px.x, 0.0)).r);
		depth = max(depth, texture(depth_texture, SCREEN_UV + vec2(0.0, px.y)).r);
		depth = max(depth, texture(depth_texture, SCREEN_UV - vec2(0.0, px.y)).r);
		world = world_at(SCREEN_UV, depth, INV_PROJECTION_MATRIX, INV_VIEW_MATRIX);
		if (world.y < -1.0) {
			discard;
		}
	}

	vec2 known = texture(knowledge, world.xz / map_size).rg;
	// Cloud noise is bounded to [-0.11, +0.11], so pixels outside the narrow transition band
	// produce exact constant shroud/fog/clear outputs without evaluating procedural fbm().
	if (known.g > 0.87 && known.r > 0.87) {
		discard;
	} else if (known.r < 0.18) {
		ALBEDO = vec3(0.012, 0.015, 0.02);
		ALPHA = 0.97;
	} else if (known.r > 0.87 && known.g < 0.18) {
		ALBEDO = vec3(0.025, 0.035, 0.055);
		ALPHA = 0.52;
	} else {
		float cloud = (fbm(world.xz * 0.9 + TIME * 0.05) - 0.5) * 0.22;
		float unexplored = 1.0 - smoothstep(0.3, 0.75, known.r + cloud);
		float unseen = 1.0 - smoothstep(0.25, 0.8, known.g + cloud * 0.6);
		ALBEDO = mix(vec3(0.025, 0.035, 0.055), vec3(0.012, 0.015, 0.02), unexplored);
		ALPHA = max(unexplored * 0.97, unseen * 0.52);
	}
}
