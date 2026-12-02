shader_type spatial;
// The roads' material (MapLoader.RoadGlazeMaterial; the node "roads" of each chunk: every highway ribbon, the paved and the unpaved, footpaths and cycleways too, there is no separate
// pavement mesh). flat_map's vertex-colour material (fully rough, no specular) but with the snow as an icy glaze instead of white (#514, snow_glaze in snow_cover.gdshaderinc):
// the road's own colour, mixed part of the way toward a pale blue-grey and a little uneven, and shinier. With snow_cover = 0 it draws what flat_map does.
render_mode diffuse_burley, specular_schlick_ggx; // StandardMaterial3D's defaults

// @include snow_cover

uniform float glaze_detail_range = 60.0; // m: the patches and streaks of the glaze are gone beyond this

varying float up;
varying vec2 wxz; // world xz, for the patches

void vertex() {
	up = snow_up(MODEL_NORMAL_MATRIX, NORMAL);
	wxz = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xz;
	// VertexColorIsSrgb, as StandardMaterial3D does it
	if (!OUTPUT_IS_SRGB) {
		COLOR.rgb = mix(pow((COLOR.rgb + vec3(0.055)) * (1.0 / (1.0 + 0.055)), vec3(2.4)), COLOR.rgb * (1.0 / 12.92), lessThan(COLOR.rgb, vec3(0.04045)));
	}
}

void fragment() {
	float detail = 1.0 - smoothstep(glaze_detail_range * 0.5, glaze_detail_range, length(VERTEX));
	float cover = snow_glaze_cover(up, wxz, detail);
	float gloss = snow_glaze_gloss(cover);
	ALBEDO = snow_glaze(COLOR.rgb, cover);
	ROUGHNESS = mix(1.0, GLAZE_ROUGHNESS, gloss);
	METALLIC = 0.0;
	SPECULAR = GLAZE_SPECULAR * gloss;
}
