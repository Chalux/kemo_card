shader_type canvas_item;

// 冒险地图节点石刻/符文状态材质：
// node_state: 0 = Locked(战争迷雾/石化), 1 = Available(流动 HDR 符文边), 2 = Active(高亮), 3 = Completed(印章铜锈)
uniform int node_state = 0;
uniform vec4 accent_color : source_color = vec4(1.0, 0.78, 0.36, 1.0);
uniform float hover_amount : hint_range(0.0, 1.0) = 0.0;
uniform float enable_fx : hint_range(0.0, 1.0) = 1.0;

void fragment() {
	vec4 base = COLOR;
	if (enable_fx < 0.5 || base.a < 0.001) {
		COLOR = base;
	} else {
		vec3 rgb = pow(max(base.rgb, vec3(0.0)), vec3(1.0 / 2.2));
		vec3 accent_srgb = pow(max(accent_color.rgb, vec3(0.0)), vec3(1.0 / 2.2));
		vec2 c = UV - vec2(0.5);
		float edge_d = max(abs(c.x), abs(c.y)) * 2.0;
		float rim = smoothstep(0.80, 1.0, edge_d);
		vec3 hdr_boost = vec3(0.0);

		if (node_state == 0) {
			// Locked: 去饱和 + 暗雾覆盖，清晰区分不可达分支。
			float luma = dot(rgb, vec3(0.299, 0.587, 0.114));
			rgb = mix(rgb, vec3(luma) * vec3(0.76, 0.74, 0.88), 0.52);
			float fog = 0.5 + 0.5 * sin(UV.x * 8.0 + UV.y * 5.0 - TIME * 0.45);
			rgb = mix(rgb, vec3(0.11, 0.09, 0.17), 0.25 + 0.12 * fog);
		} else if (node_state == 1) {
			// Available: 流动 HDR 符文描边 + 悬停斜向扫光。
			float angle = atan(c.y, c.x);
			float spark = pow(0.5 + 0.5 * sin(angle * 2.0 - TIME * 3.1), 3.0);
			float pulse = 0.68 + 0.32 * sin(TIME * 3.4);
			rgb = mix(rgb, accent_srgb, rim * (0.28 + 0.36 * spark + 0.22 * hover_amount));
			float sweep_pos = fract(TIME * (0.32 + hover_amount * 0.55)) * 2.4 - 1.2;
			float sweep = exp(-pow((UV.x * 0.8 + UV.y * 0.5 - 0.65) - sweep_pos, 2.0) * 32.0);
			rgb += accent_srgb * sweep * (0.08 + 0.22 * hover_amount);
			hdr_boost = accent_color.rgb * rim * (0.18 * pulse + 0.32 * spark + 0.24 * hover_amount);
		} else if (node_state == 2) {
			// Active: 稳定温暖内辉光 + HDR 镶边。
			float inner_glow = smoothstep(0.95, 0.05, length(c) * 1.4);
			rgb += accent_srgb * inner_glow * 0.16;
			rgb = mix(rgb, accent_srgb, rim * 0.58);
			hdr_boost = accent_color.rgb * (rim * 0.42 + inner_glow * 0.08);
		} else {
			// Completed: 古铜羊皮纸包浆 + 淡斜纹封印印章感。
			float luma = dot(rgb, vec3(0.299, 0.587, 0.114));
			vec3 bronze = mix(vec3(luma), vec3(0.58, 0.46, 0.32), 0.38);
			float stripe = step(0.84, fract((UV.x + UV.y) * 5.0));
			rgb = mix(rgb, bronze * 0.82, 0.55) + vec3(0.18, 0.13, 0.08) * stripe * 0.22;
		}

		vec3 linear_out = pow(max(rgb, vec3(0.0)), vec3(2.2)) + hdr_boost;
		COLOR = vec4(linear_out, base.a);
	}
}
