shader_type sky;

// Procedural orbital vista sky shader: deep space pinpoint starfield + sunlit planetary limb
// visible through the open hangar bay portal (-Z). Zero runtime mesh primitives.

uniform vec3 space_zenith : source_color = vec3(0.006, 0.011, 0.024);
uniform vec3 space_horizon : source_color = vec3(0.018, 0.034, 0.064);
uniform vec3 planet_ocean : source_color = vec3(0.045, 0.135, 0.275);
uniform vec3 planet_cloud : source_color = vec3(0.74, 0.80, 0.88);
uniform vec3 atmo_rim_color : source_color = vec3(0.28, 0.64, 0.98);
uniform vec3 sun_tint : source_color = vec3(1.0, 0.93, 0.82);

float hash31(vec3 p) {
	p = fract(p * 0.1031);
	p += dot(p, p.yzx + 33.33);
	return fract((p.x + p.y) * p.z);
}

vec3 hash33(vec3 p) {
	p = fract(p * vec3(0.1031, 0.1030, 0.0973));
	p += dot(p, p.yxz + 33.33);
	return fract((p.xxy + p.yxx) * p.zyx);
}

float value_noise(vec3 p) {
	vec3 i = floor(p);
	vec3 f = fract(p);
	f = f * f * (3.0 - 2.0 * f);
	float n000 = hash31(i + vec3(0.0, 0.0, 0.0));
	float n100 = hash31(i + vec3(1.0, 0.0, 0.0));
	float n010 = hash31(i + vec3(0.0, 1.0, 0.0));
	float n110 = hash31(i + vec3(1.0, 1.0, 0.0));
	float n001 = hash31(i + vec3(0.0, 0.0, 1.0));
	float n101 = hash31(i + vec3(1.0, 0.0, 1.0));
	float n011 = hash31(i + vec3(0.0, 1.0, 1.0));
	float n111 = hash31(i + vec3(1.0, 1.0, 1.0));
	return mix(
		mix(mix(n000, n100, f.x), mix(n010, n110, f.x), f.y),
		mix(mix(n001, n101, f.x), mix(n011, n111, f.x), f.y),
		f.z
	);
}

float fbm(vec3 p) {
	float v = 0.0;
	float a = 0.5;
	for (int i = 0; i < 5; i++) {
		v += a * value_noise(p);
		p = p * 2.12 + vec3(17.1, 31.7, 11.3);
		a *= 0.48;
	}
	return v;
}

vec3 star_layer(vec3 dir, float grid_scale, float density_thresh, float radius_px) {
	vec3 scaled = dir * grid_scale;
	vec3 cell = floor(scaled);
	vec3 local = fract(scaled) - 0.5;
	vec3 rnd = hash33(cell);
	if (rnd.x < density_thresh) {
		return vec3(0.0);
	}
	vec3 star_offset = (rnd - 0.5) * 0.55;
	float dist = length(local - star_offset);
	float core = smoothstep(radius_px, 0.0, dist);
	float brightness = pow((rnd.x - density_thresh) / (1.0 - density_thresh), 1.6);
	vec3 tint = mix(vec3(0.76, 0.88, 1.0), vec3(1.0, 0.92, 0.80), rnd.y);
	return tint * core * (0.35 + 1.35 * brightness);
}

void sky() {
	vec3 dir = normalize(EYEDIR);

	// Base cosmic space gradient
	float h_grad = clamp(1.0 - abs(dir.y), 0.0, 1.0);
	vec3 col = mix(space_zenith, space_horizon, pow(h_grad, 3.2) * 0.62);

	// Two layers of smooth pinpoint stars (zero blocky squares)
	col += star_layer(dir, 95.0, 0.985, 0.075);
	col += star_layer(dir, 185.0, 0.988, 0.085) * 0.65;

	// Planetary disk positioned below-ahead through the open -Z bay portal
	vec3 planet_center = normalize(vec3(-0.14, -0.56, -0.82));
	float planet_ang_radius = 0.50;
	float cos_ang = dot(dir, planet_center);
	float ang = acos(clamp(cos_ang, -1.0, 1.0));

	// Grazing orbital sun direction (upper-right through portal)
	vec3 sun_dir = normalize(vec3(0.48, 0.28, -0.83));

	if (ang < planet_ang_radius) {
		float rim_t = clamp(ang / planet_ang_radius, 0.0, 1.0);
		vec3 surface_n = normalize(dir - planet_center * cos_ang + planet_center * sqrt(max(0.0, 1.0 - rim_t * rim_t)));
		float ndotl = smoothstep(-0.16, 0.62, dot(surface_n, sun_dir));

		float clouds = fbm(dir * 18.0 + vec3(2.3, -1.1, 4.7));
		float wisps = fbm(dir * 38.0 + vec3(-4.1, 6.2, 1.9));
		float cloud_mask = smoothstep(0.44, 0.70, clouds * 0.78 + wisps * 0.22);
		vec3 albedo = mix(planet_ocean, planet_cloud, cloud_mask * 0.82);

		vec3 lit_planet = albedo * (0.04 + 1.18 * ndotl) * sun_tint;
		float fresnel = pow(rim_t, 3.4);
		lit_planet += atmo_rim_color * fresnel * (0.28 + 1.25 * ndotl);
		col = lit_planet;
	} else {
		float halo_dist = ang - planet_ang_radius;
		float halo = exp(-halo_dist * 21.0);
		float sun_side = smoothstep(-0.15, 0.85, dot(dir, sun_dir));
		col += atmo_rim_color * halo * (0.26 + 1.40 * sun_side);
	}

	// Distant orbital sun corona
	float sun_dot = max(dot(dir, sun_dir), 0.0);
	col += sun_tint * pow(sun_dot, 480.0) * 3.8;
	col += vec3(0.45, 0.65, 0.92) * pow(sun_dot, 26.0) * 0.14;

	COLOR = col;
}
