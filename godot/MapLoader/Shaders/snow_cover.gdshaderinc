// Snow on the ground while it snows (Weather, #514, GLOSSARY "Snow"): shared by flat_map, ground_tex_map, props_tree_cut and pack_tree (spliced in at
// the include marker line of the shader), and by the shooter's house_destruction shader (at its snow marker line, SnowCover.Splice).
// snow_cover is one global shader parameter (0..1), set every frame by the client from DayNightCycle.Snow (SnowCover.Set); at 0 snow_mix returns its input
// unchanged, so a clear sky draws what it always drew. Surfaces that face up take the snow: the caller passes the WORLD normal's y.
// Water and ice have their own shaders and do not include this (the ice is never covered with snow); glass panes use the plain StandardMaterial3D.
// Roads do not go white: they take snow_glaze (below), an icy glaze with the road still showing through (road_map.gdshader).
global uniform float snow_cover;

// Nothing below this world height is covered: a building's interior (its floor, sills, stairs, the tops of its partitions) lies under its ceiling, its roof above.
// MapLoader gives each hollow house and each enterable landmark its own material with its ceiling here (MapLoader.Snow.cs); the default covers everything.
uniform float snow_min_y = -1.0e6;

// Linear albedo of snow: white, a little blue, a little under 1 so the sun does not burn it out.
const vec3 SNOW_ALBEDO = vec3(0.78, 0.84, 0.95);

// The world normal's y as the vertex stage gives it: object normal to world (MODEL_NORMAL_MATRIX keeps a scaled model right).
float snow_up(mat3 model_normal, vec3 object_normal) {
	return normalize(model_normal * object_normal).y;
}

// albedo -> snow where the surface faces up (flat ground and roofs fully, slopes steeper than ~55 degrees stay bare), by how far the snow has come.
vec3 snow_mix(vec3 albedo, float up) {
	return mix(albedo, SNOW_ALBEDO, smoothstep(0.55, 0.85, up) * snow_cover);
}

// The same, but only at or above snow_min_y (world y): a roof, not the floor under it.
vec3 snow_mix_above(vec3 albedo, float up, float world_y) {
	return snow_mix(albedo, up * step(snow_min_y, world_y));
}

// ---- the icy glaze of roads (road_map) ---------------------------------------------------------------------------------------------------------------------------
// A road in the snow is iced over, not white: its own colour mixed part of the way toward a pale blue-grey, a little uneven, and shinier. Same snow_cover, same
// up-facing test as snow_mix, so snow_cover = 0 leaves the road as it was (cover 0 -> glaze 0 -> roughness 1, no specular).

// Linear albedo of the glaze: pale blue-grey ice.
const vec3 GLAZE_ALBEDO = vec3(0.50, 0.62, 0.76);
// The most of the road's colour that is replaced at full cover, so the asphalt, the gravel and the path always show through.
const float GLAZE_MAX = 0.6;
// Road roughness under the full glaze (1 is the bare road).
const float GLAZE_ROUGHNESS = 0.22;
// Specular of the full glaze (the bare road has none).
const float GLAZE_SPECULAR = 0.6;

float glaze_hash(vec2 p) {
	return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453);
}

float glaze_noise(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	f = f * f * (3.0 - 2.0 * f);
	return mix(mix(glaze_hash(i), glaze_hash(i + vec2(1.0, 0.0)), f.x), mix(glaze_hash(i + vec2(0.0, 1.0)), glaze_hash(i + vec2(1.0, 1.0)), f.x), f.y);
}

// How much of the road the glaze has taken, 0..GLAZE_MAX: 0 where the surface does not face up or the snow has not come; thinner and thicker patches and streaks over the
// world position `p` (xz); `detail` is 1 near the camera and 0 far away, where the patches are their mean so a far road cannot shimmer.
float snow_glaze_cover(float up, vec2 p, float detail) {
	float n = glaze_noise(p * 0.45) * 0.55 + glaze_noise(p * vec2(0.9, 3.1) + 5.0) * 0.45;   // patches, and streaks stretched along z
	float thick = mix(0.75, 0.45 + 0.55 * n, detail);
	return smoothstep(0.55, 0.85, up) * snow_cover * GLAZE_MAX * thick / 0.75;
}

// albedo -> the glaze over it: the road's colour mixed toward the ice tint by `cover` (from snow_glaze_cover).
vec3 snow_glaze(vec3 albedo, float cover) {
	return mix(albedo, GLAZE_ALBEDO, cover);
}

// 0 for the bare road, 1 for the full glaze: how shiny the road is (roughness and specular follow it).
float snow_glaze_gloss(float cover) {
	return clamp(cover / GLAZE_MAX, 0.0, 1.0);
}
