shader_type spatial;
// The ice sheet (docs/ice.md, #513) and its shards. OPAQUE: no blending, so the ice never flickers against the water's own blend or its waves. The translucency is
// faked: a pale ice colour that deepens to blue where the sheet is "thick" (a slow noise of the world position), a fresnel rim toward the sky colour, a fine frost
// grain, and a few cracks (cell edges of a hashed voronoi). The top face is a little brighter than the sides, which read as the cut through the slab.
// Everything is cheap maths on the world position, no textures; the grain and the cracks fade out with distance (detail_range), so far ice is a flat colour that cannot shimmer.
// A shard sinking away sets fade below 1: the fragment is discarded by an interleaved-gradient dither (alpha hash), still no blending.
render_mode cull_back, depth_draw_opaque, diffuse_burley, specular_schlick_ggx;

uniform vec4 ice_colour : source_color = vec4(0.74, 0.88, 0.95, 1.0);   // thin, clear ice
uniform vec4 deep_colour : source_color = vec4(0.17, 0.40, 0.64, 1.0);  // thick ice seen through: toward deep blue
uniform vec4 frost_colour : source_color = vec4(0.93, 0.97, 1.0, 1.0);
uniform vec4 sky_colour : source_color = vec4(0.72, 0.85, 0.96, 1.0);   // what the fresnel rim reflects
uniform float top_boost = 1.12;        // the top face is this much brighter than the sides
uniform float frost_amount = 0.5;      // 0..1: how much of the top is fine white frost
uniform float crack_amount = 0.5;      // 0..1: how strong the crack lines are
uniform float detail_range = 70.0;     // m: grain and cracks are gone beyond this
// TODO(#514): when this merges with the snow cover branch, replace this line by `global uniform float snow_cover;` (declared at run time by SnowCover.Set, 0..1,
// the same value the map's covered shaders read) and delete the default; until then it stays 0 and the top face has no snow dusting.
uniform float snow_cover : hint_range(0.0, 1.0) = 0.0;
uniform float fade : hint_range(0.0, 1.0) = 1.0;   // 1: solid; below: dithered away (a shard sinking)

varying vec3 world_pos;
varying vec3 world_nrm;

float hash21(vec2 p) {
	return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453);
}

vec2 hash22(vec2 p) {
	return fract(sin(vec2(dot(p, vec2(127.1, 311.7)), dot(p, vec2(269.5, 183.3)))) * 43758.5453);
}

float vnoise(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	f = f * f * (3.0 - 2.0 * f);
	return mix(mix(hash21(i), hash21(i + vec2(1.0, 0.0)), f.x), mix(hash21(i + vec2(0.0, 1.0)), hash21(i + vec2(1.0, 1.0)), f.x), f.y);
}

// distance to the nearest cell edge of a jittered grid (0 on an edge): the crack lines
float cell_edge(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	float d1 = 8.0;
	float d2 = 8.0;
	for (int y = -1; y <= 1; y++) {
		for (int x = -1; x <= 1; x++) {
			vec2 g = vec2(float(x), float(y));
			vec2 r = g + hash22(i + g) - f;
			float d = dot(r, r);
			if (d < d1) {
				d2 = d1;
				d1 = d;
			} else if (d < d2) {
				d2 = d;
			}
		}
	}
	return sqrt(d2) - sqrt(d1);
}

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	world_nrm = normalize(mat3(MODEL_MATRIX) * NORMAL);
}

void fragment() {
	if (fade < 1.0) {
		// a dither threshold from the pixel (interleaved gradient noise): the fraction fade of the pixels stay
		float h = fract(52.9829189 * fract(dot(FRAGCOORD.xy, vec2(0.06711056, 0.00583715))));
		if (h >= fade) {
			discard;
		}
	}
	vec2 p = world_pos.xz;
	float top = smoothstep(0.55, 0.85, world_nrm.y);
	float detail = 1.0 - smoothstep(detail_range * 0.5, detail_range, length(VERTEX));

	// "thickness": slow patches of clear and thick ice; the sides (a cut through the slab) are always thick
	float thick = vnoise(p * 0.13) * 0.65 + vnoise(p * 0.55 + 7.0) * 0.35;
	thick = mix(0.75, smoothstep(0.30, 0.85, thick), top);
	vec3 col = mix(ice_colour.rgb, deep_colour.rgb, thick * 0.75);

	// fine frost on the top face, and cracks
	float grain = smoothstep(0.55, 0.80, vnoise(p * 7.0)) * vnoise(p * 0.9);
	float frost = top * detail * frost_amount * grain;
	float width = 0.03 + 0.02 * (1.0 - detail);
	float crack = (1.0 - smoothstep(0.0, width, cell_edge(p * 0.7))) * top * detail * crack_amount;
	col = mix(col, frost_colour.rgb, clamp(frost, 0.0, 1.0));
	col = mix(col, frost_colour.rgb * 0.8, crack * 0.6);

	// top brighter than the sides
	col *= mix(0.92, top_boost, top);

	// the fresnel rim: grazing view reflects the sky
	float fres = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 4.0);
	col = mix(col, sky_colour.rgb, fres * 0.55);

	// snow dusting on the top face, a little patchy (the global snow_cover, #514)
	col = mix(col, vec3(0.93, 0.96, 1.0), top * snow_cover * (0.6 + 0.4 * vnoise(p * 3.0)));

	ALBEDO = col;
	ROUGHNESS = clamp(mix(0.12, 0.6, frost) + crack * 0.2 + snow_cover * top * 0.5, 0.0, 1.0);
	SPECULAR = 0.65;
	METALLIC = 0.0;
}
