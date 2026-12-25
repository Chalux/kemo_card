shader_type canvas_item;

// 冒险地图环境氛围层：程序化漂移雾气、柔和斜向神庙光束、古卷内边缘暗框。
uniform vec4 fog_color : source_color = vec4(0.62, 0.56, 0.78, 0.22);
uniform vec4 ray_color : source_color = vec4(1.15, 0.88, 0.52, 0.16);
uniform vec4 frame_tint : source_color = vec4(0.04, 0.03, 0.08, 0.78);
uniform float fog_density : hint_range(0.0, 1.0) = 0.55;
uniform float ray_strength : hint_range(0.0, 1.0) = 0.55;
uniform float wind_speed : hint_range(0.0, 0.3) = 0.04;
uniform float enable_fx : hint_range(0.0, 1.0) = 1.0;

float hash21(vec2 p) {
	p = fract(p * vec2(123.34, 456.21));
	p += dot(p, p + 45.32);
	return fract(p.x * p.y);
}

float value_noise(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	vec2 u = f * f * (3.0 - 2.0 * f);
	float a = hash21(i);
	float b = hash21(i + vec2(1.0, 0.0));
	float c = hash21(i + vec2(0.0, 1.0));
	float d = hash21(i + vec2(1.0, 1.0));
	return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);
}

float fbm(vec2 p) {
	float v = 0.0;
	float amp = 0.5;
	v += value_noise(p) * amp;
	p = p * 2.03 + vec2(17.1, 31.7);
	amp *= 0.5;
	v += value_noise(p) * amp;
	p = p * 2.01 + vec2(41.3, 13.9);
	amp *= 0.5;
	v += value_noise(p) * amp;
	return v;
}

void fragment() {
	// 古卷内边缘暗框，即使关闭高阶特效也保留干净收边。
	vec2 edge = min(UV, vec2(1.0) - UV);
	float border_mask = 1.0 - smoothstep(0.0, 0.14, min(edge.x * 1.15, edge.y));
	vec3 col = frame_tint.rgb;
	float alpha = border_mask * frame_tint.a;

	if (enable_fx >= 0.5) {
		// 漂移雾气（双层反向流动，避免单调平移）。
		float t = TIME * wind_speed;
		float n1 = fbm(UV * vec2(4.2, 2.8) + vec2(t, -t * 0.35));
		float n2 = fbm(UV * vec2(6.5, 4.0) + vec2(-t * 0.65, t * 0.25));
		float mist = smoothstep(0.30, 0.85, (n1 * 0.65 + n2 * 0.35));
		float mist_height = mix(0.55, 1.1, UV.y);
		float fog_a = mist * fog_density * fog_color.a * mist_height;

		// 斜向神庙光束。
		float beam_coord = (UV.x * 1.15 - UV.y * 0.55) * 9.0 + TIME * 0.22;
		float shafts = pow(0.5 + 0.5 * sin(beam_coord), 4.0);
		float shafts2 = pow(0.5 + 0.5 * sin(beam_coord * 0.47 - TIME * 0.11 + 1.4), 3.0);
		float ray_fade = smoothstep(1.05, 0.08, UV.y) * smoothstep(0.0, 0.35, UV.x);
		float ray_a = (shafts * 0.6 + shafts2 * 0.4) * ray_strength * ray_color.a * ray_fade;

		vec3 atmos_rgb = fog_color.rgb * fog_a + ray_color.rgb * ray_a;
		float atmos_a = clamp(fog_a + ray_a, 0.0, 0.65);

		float total_a = clamp(alpha + atmos_a * (1.0 - alpha), 0.0, 0.92);
		col = total_a > 0.001
			? (col * alpha + atmos_rgb * (1.0 - alpha)) / total_a
			: col;
		alpha = total_a;
	}

	COLOR = vec4(col, alpha);
}
