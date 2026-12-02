shader_type spatial;
// The Soccer event's ball: white, with a black spot at each of the twelve corners of an icosahedron (the pentagons of the classic ball) and thin dark seams
// towards the twenty face centres. Drawn in the ball's own space, so it turns with the ball.

varying vec3 local_pos;

void vertex() {
	local_pos = VERTEX;
}

void fragment() {
	vec3 n = normalize(local_pos);
	const float PHI = 1.6180339887;
	vec3 corners[12] = vec3[12](
		vec3(0.0, 1.0, PHI), vec3(0.0, -1.0, PHI), vec3(0.0, 1.0, -PHI), vec3(0.0, -1.0, -PHI),
		vec3(1.0, PHI, 0.0), vec3(-1.0, PHI, 0.0), vec3(1.0, -PHI, 0.0), vec3(-1.0, -PHI, 0.0),
		vec3(PHI, 0.0, 1.0), vec3(PHI, 0.0, -1.0), vec3(-PHI, 0.0, 1.0), vec3(-PHI, 0.0, -1.0));
	float best = -1.0;
	for (int i = 0; i < 12; i++) {
		best = max(best, dot(n, normalize(corners[i])));
	}
	float spot = smoothstep(0.915, 0.93, best); // about 22 degrees round each corner
	// seams: the edge between a pentagon's spot and its neighbours, a ring a little outside the spot
	float seam = (1.0 - smoothstep(0.0, 0.012, abs(best - 0.86))) * 0.55;
	vec3 white = vec3(0.92, 0.92, 0.90);
	vec3 black = vec3(0.035);
	ALBEDO = mix(mix(white, vec3(0.45), seam), black, spot);
	ROUGHNESS = 0.55;
}
