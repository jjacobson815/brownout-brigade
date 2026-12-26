// Mottled grass and dirt, so the ground gives a sense of scale and speed.
shader_type spatial;

#include "noise.gdshaderinc"

uniform vec3 grass : source_color = vec3(0.21, 0.25, 0.2);
uniform vec3 dirt : source_color = vec3(0.27, 0.25, 0.2);

varying vec3 world;

void vertex() {
	world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
	float patches = smoothstep(0.45, 0.68, value_noise(world.xz * 0.22) * 0.7 + value_noise(world.xz * 0.46 + 3.7) * 0.3);
	float grain = value_noise(world.xz * 3.1) - 0.5;
	ALBEDO = mix(grass, dirt, patches) * (1.0 + grain * 0.35);
	ROUGHNESS = 0.95;
}
