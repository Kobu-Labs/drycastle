shader_type spatial;
// The shared flat vertex-colour map material (MapLoader.FlatMaterial: vertex colours as albedo, fully rough, no specular) with the snow cover
// (#514) on what faces up. With snow_cover = 0 it draws what the StandardMaterial3D does (it is props_tree_cut without the cut). A hollow house or an
// enterable landmark has a material of its own with snow_min_y = its ceiling, so only its roof turns white (MapLoader.RoofMaterial).
render_mode diffuse_burley, specular_schlick_ggx; // StandardMaterial3D's defaults

// @include snow_cover

varying float up;
varying float wy; // world y, for snow_min_y (a building's roof against its interior)

void vertex() {
	up = snow_up(MODEL_NORMAL_MATRIX, NORMAL);
	wy = (MODEL_MATRIX * vec4(VERTEX, 1.0)).y;
	// VertexColorIsSrgb, as StandardMaterial3D does it
	if (!OUTPUT_IS_SRGB) {
		COLOR.rgb = mix(pow((COLOR.rgb + vec3(0.055)) * (1.0 / (1.0 + 0.055)), vec3(2.4)), COLOR.rgb * (1.0 / 12.92), lessThan(COLOR.rgb, vec3(0.04045)));
	}
}

void fragment() {
	ALBEDO = snow_mix_above(COLOR.rgb, up, wy);
	ROUGHNESS = 1.0;
	METALLIC = 0.0;
	SPECULAR = 0.0;
}
