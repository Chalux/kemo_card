shader_type canvas_item;

// Boss 节点觉醒着色器：未解锁时沉寂石化，解锁后脉冲赤金 HDR 光环 + 斜向金属扫光。
uniform float awake : hint_range(0.0, 1.0) = 0.0;
uniform float hover : hint_range(0.0, 1.0) = 0.0;
uniform float enable_fx : hint_range(0.0, 1.0) = 1.0;

void fragment() {
	vec4 base = COLOR;
	if (enable_fx < 0.5 || base.a < 0.001) {
		COLOR = base;
	} else {
		vec3 rgb = pow(max(base.rgb, vec3(0.0)), vec3(1.0 / 2.2));
		vec2 c = UV - vec2(0.5);
		float edge_d = max(abs(c.x), abs(c.y)) * 2.0;
		float rim = smoothstep(0.76, 1.0, edge_d);
		vec3 hdr_boost = vec3(0.0);

		if (awake < 0.5) {
			float luma = dot(rgb, vec3(0.299, 0.587, 0.114));
			rgb = mix(rgb, vec3(luma) * vec3(0.72, 0.68, 0.78), 0.56);
		} else {
			float pulse = 0.5 + 0.5 * sin(TIME * 3.2);
			vec3 crimson = vec3(1.0, 0.34, 0.24);
			vec3 gold = vec3(1.0, 0.78, 0.32);
			vec3 aura = mix(crimson, gold, pulse);

			float sweep_pos = fract(TIME * 0.42) * 2.6 - 1.3;
			float sweep = exp(-pow((UV.x * 0.9 - UV.y * 0.35 - 0.3) - sweep_pos, 2.0) * 28.0);
			rgb += aura * (sweep * (0.14 + 0.16 * hover) + rim * (0.28 + 0.26 * pulse));

			vec3 linear_aura = mix(vec3(1.38, 0.52, 0.34), vec3(1.35, 0.98, 0.42), pulse);
			hdr_boost = linear_aura * rim * (0.24 + 0.24 * pulse + 0.20 * hover);
		}

		vec3 linear_out = pow(max(rgb, vec3(0.0)), vec3(2.2)) + hdr_boost;
		COLOR = vec4(linear_out, base.a);
	}
}
