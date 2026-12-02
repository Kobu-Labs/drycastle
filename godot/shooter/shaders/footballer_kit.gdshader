shader_type spatial;
// A Footballer's body (Soccer event): the pack's atlas colours, with the jersey (the vertices FootballerView marked in the red vertex colour: chest, back and
// short sleeves) in the team's kit colour. The jersey is a flat kit colour with a trace of the cloth's own tone, so the shirt reads as the team from far off.

uniform sampler2D atlas : source_color, filter_linear_mipmap, repeat_disable;
uniform vec3 kit : source_color = vec3(0.7, 0.2, 0.2);

void fragment() {
	vec3 base = texture(atlas, UV).rgb;
	float jersey = smoothstep(0.35, 0.65, COLOR.r);
	float tone = dot(base, vec3(0.33)) * 0.25 + 0.875; // 0.875..1.125: the cloth's folds and trim, lightly
	ALBEDO = mix(base, kit * tone, jersey);
	ROUGHNESS = 0.9;
}
