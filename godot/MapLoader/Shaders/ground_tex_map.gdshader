shader_type spatial;
// A library texture (detail patches: dirt, gravel, moss, mud, ...) times the vertex colour, as MapLoader.TextureMaterial draws it, with the snow cover (#514)
// on what faces up. Opaque textures only (a cut-out one keeps its StandardMaterial3D).
render_mode diffuse_burley, specular_schlick_ggx;

// @include snow_cover

uniform sampler2D albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;

varying float up;

void vertex() {
	up = snow_up(MODEL_NORMAL_MATRIX, NORMAL);
	// VertexColorIsSrgb, as StandardMaterial3D does it
	if (!OUTPUT_IS_SRGB) {
		COLOR.rgb = mix(pow((COLOR.rgb + vec3(0.055)) * (1.0 / (1.0 + 0.055)), vec3(2.4)), COLOR.rgb * (1.0 / 12.92), lessThan(COLOR.rgb, vec3(0.04045)));
	}
}

void fragment() {
	ALBEDO = snow_mix(texture(albedo_tex, UV).rgb * COLOR.rgb, up);
	ROUGHNESS = 1.0;
	METALLIC = 0.0;
	SPECULAR = 0.0;
}
