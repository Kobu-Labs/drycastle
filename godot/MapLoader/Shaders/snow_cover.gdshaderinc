// Snow on the ground while it snows (Weather, #514, GLOSSARY "Snow"): shared by flat_map, ground_tex_map, props_tree_cut and pack_tree (spliced in at
// the include marker line of the shader), and by the shooter's house_destruction shader (at its snow marker line, SnowCover.Splice).
// snow_cover is one global shader parameter (0..1), set every frame by the client from DayNightCycle.Snow (SnowCover.Set); at 0 snow_mix returns its input
// unchanged, so a clear sky draws what it always drew. Surfaces that face up take the snow: the caller passes the WORLD normal's y.
// Water and ice have their own shaders and do not include this; glass panes use the plain StandardMaterial3D.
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
