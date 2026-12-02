shader_type spatial;
// The ice sheet (docs/ice.md, #513) and its shards. OPAQUE: no blending, so the ice never flickers against the water's own blend or its waves. The translucency is
// faked from the depth of the water under the ice, which the mesher puts in the vertex colour (IceMeshData: COLOR.r = 1 - depth / IceConsts.DepthScaleM, so 1 is "the bed is
// right under it" and 0 is deep): shallow ice is a lighter blue-green with a hint of the bed's tone showing through, deep ice is a near-black blue. The top is glossy (low
// roughness: the sky and the sun reflect in it, plus a fresnel rim toward the sky colour) and carries a faint inner layer of bubbles and cracks that sits a little below the
// surface (it shifts with the view, as if it were inside) and fades out with distance (detail_range), so far ice is flat and cannot shimmer. The sides, a cut through the slab,
// are a lighter cyan: thick ice edges. No snow: the ice is never white (the owner's call), the shader reads no snow global.
// A shard (a plain box, no vertex colour: COLOR is white) is the shallow, light ice. A shard sinking away sets fade below 1: the fragment is discarded by an
// interleaved-gradient dither (alpha hash), still no blending.
render_mode cull_back, depth_draw_opaque, diffuse_burley, specular_schlick_ggx;

uniform vec4 shallow_colour : source_color = vec4(0.10, 0.27, 0.38, 1.0);   // thin ice over a shallow bed: lighter blue-green
uniform vec4 bed_colour : source_color = vec4(0.20, 0.18, 0.12, 1.0);       // the bed's tone, a little of it showing through the thinnest ice
uniform vec4 deep_colour : source_color = vec4(0.004, 0.02, 0.075, 1.0);    // over deep water: near-black blue
uniform vec4 edge_colour : source_color = vec4(0.24, 0.55, 0.68, 1.0);      // the cut sides: thick ice edges, lighter and cyan
uniform vec4 inner_colour : source_color = vec4(0.30, 0.55, 0.72, 1.0);     // bubbles and cracks inside
uniform vec4 sky_colour : source_color = vec4(0.45, 0.62, 0.80, 1.0);       // what the fresnel rim reflects
uniform float inner_amount = 0.5;      // 0..1: how visible the inner bubbles and cracks are (they stay faint)
uniform float inner_depth_m = 0.35;    // how far below the top the inner layer seems to lie (the parallax)
uniform float detail_range = 70.0;     // m: bubbles and cracks are gone beyond this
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

// a few small round bubbles: one possible bubble a grid cell, in about every third cell
float bubbles(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	vec2 c = 0.25 + 0.5 * hash22(i + 11.0);
	float r = 0.07 + 0.11 * hash21(i + 5.0);
	float present = step(0.66, hash21(i + 23.0));
	return present * (1.0 - smoothstep(r * 0.5, r, length(f - c)));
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
	float under = smoothstep(0.55, 0.85, -world_nrm.y);
	float side = clamp(1.0 - top - under, 0.0, 1.0);
	float detail = 1.0 - smoothstep(detail_range * 0.5, detail_range, length(VERTEX));

	// the water under the ice, from the mesher: 1 = the bed right under, 0 = deep. Slow patches vary it a little, so a big sheet is not one flat tone.
	float shallow = clamp(COLOR.r, 0.0, 1.0);
	float patch_n = vnoise(p * 0.11) * 0.65 + vnoise(p * 0.5 + 7.0) * 0.35;
	float depth_t = smoothstep(0.04, 0.5, 1.0 - shallow + (patch_n - 0.5) * 0.12);
	vec3 col = mix(shallow_colour.rgb, deep_colour.rgb, depth_t);
	float bed = (1.0 - depth_t) * (1.0 - depth_t) * 0.3;
	col = mix(col, bed_colour.rgb, bed * top);
	col *= mix(1.0, 0.6, under);   // seen from below: thick

	// the inner layer: bubbles and cracks that lie a little below the top, so they slide against it as the view moves
	vec3 wv = normalize((INV_VIEW_MATRIX * vec4(VIEW, 0.0)).xyz);   // toward the camera, in the world
	vec2 pin = p - wv.xz * (inner_depth_m / max(wv.y, 0.25));
	float inside_k = 0.0;
	float crack = 0.0;
	if (detail > 0.01 && top > 0.01) {
		float width = 0.03 + 0.02 * (1.0 - detail);
		crack = (1.0 - smoothstep(0.0, width, cell_edge(pin * 0.6))) * 0.8;
		float bub = bubbles(pin * 4.0) * 0.6 + bubbles(pin * 9.0 + 3.0) * 0.4;
		inside_k = clamp(crack + bub, 0.0, 1.0) * top * detail * inner_amount * (1.0 - depth_t * 0.4);
	}
	col = mix(col, inner_colour.rgb, inside_k * 0.55);

	// the sides: lighter, cyan, a little uneven
	col = mix(col, edge_colour.rgb * (0.85 + 0.3 * vnoise(p * 6.0 + world_pos.y * 9.0)), side);

	// the fresnel rim: a grazing view reflects the sky
	float fres = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 4.0);
	col = mix(col, sky_colour.rgb, fres * 0.5);

	ALBEDO = col;
	// glossy clear top (the sky and the sun reflect in it), a little duller at the cracks and on the sides
	ROUGHNESS = clamp(mix(mix(0.22, 0.35, side), 0.05, top) + crack * inner_amount * 0.2, 0.0, 1.0);
	SPECULAR = 0.85;
	METALLIC = 0.0;
}
