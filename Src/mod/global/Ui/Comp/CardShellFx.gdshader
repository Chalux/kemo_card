shader_type canvas_item;

// 平铺卡壳表面材质：仅挂在 CardFace 面板上，保证卡面 12px 像素文字完全锐利可读。
// 在感知空间（gamma）计算后转回线性输出，适配 HDR 2D 辉光。
uniform float bevel_strength : hint_range(0.0, 1.5) = 0.85;
uniform float foil_strength : hint_range(0.0, 1.0) = 0.0;
uniform float hover_amount : hint_range(0.0, 1.0) = 0.0;
uniform float sheen_phase : hint_range(-1.5, 2.5) = -1.5;
uniform float synergy_glow : hint_range(0.0, 1.0) = 0.0;
uniform vec4 synergy_color : source_color = vec4(1.0, 0.78, 0.32, 1.0);
uniform float enable_fx : hint_range(0.0, 1.0) = 1.0;

void fragment() {
	vec4 base = COLOR;
	if (base.a <= 0.001) {
		COLOR = base;
	} else {
		vec3 rgb = pow(max(base.rgb, vec3(0.0)), vec3(1.0 / 2.2));
		vec2 c = UV - vec2(0.5);
		vec2 edge_d = abs(c) * 2.0;

		// 静态立体倒角：左上受光、右下背光，边缘轻压暗。
		float bevel = dot(c, vec2(-0.68, -0.73)) * 2.0;
		float inner = smoothstep(0.76, 1.0, max(edge_d.x, edge_d.y));
		rgb *= 1.0 + bevel_strength * bevel * 0.08 - inner * 0.14;

		vec3 hdr_boost = vec3(0.0);
		if (enable_fx >= 0.5) {
			float rim = smoothstep(0.84, 1.0, max(edge_d.x, edge_d.y));

			// 稀有度镭射虹彩：低频柔和流动，悬停时略微增强，不遮盖文字。
			if (foil_strength > 0.001) {
				float phase = dot(c, vec2(1.8, 1.1)) * 2.4 + TIME * 0.45;
				vec3 foil = 0.5 + 0.5 * cos(6.28318 * (phase + vec3(0.0, 0.33, 0.67)));
				float foil_mask = mix(0.28, 1.0, rim) * mix(0.12, 0.24, hover_amount);
				rgb += foil * foil_strength * foil_mask;
			}

			// 悬停斜向扫光带：由 C# 驱动 sheen_phase 从 -1.2 扫至 2.2。
			if (sheen_phase > -1.2 && sheen_phase < 2.2) {
				float band_coord = (UV.x * 0.72 + UV.y * 0.68) - sheen_phase;
				float sheen = exp(-band_coord * band_coord * 36.0);
				rgb += vec3(1.0, 0.97, 0.90) * sheen * 0.26;
			}

			// 悬停边缘微亮。
			if (hover_amount > 0.001) {
				rgb += vec3(1.0, 0.94, 0.82) * rim * hover_amount * 0.18;
			}

			// 联动 / 减费高亮呼吸边（HDR 线性加色）。
			if (synergy_glow > 0.001) {
				float pulse = 0.68 + 0.32 * sin(TIME * 4.0);
				vec3 syn_srgb = pow(max(synergy_color.rgb, vec3(0.0)), vec3(1.0 / 2.2));
				rgb = mix(rgb, syn_srgb, rim * synergy_glow * (0.28 + 0.20 * pulse));
				hdr_boost += synergy_color.rgb * rim * synergy_glow * pulse * 0.55;
			}
		}

		vec3 linear_out = pow(max(rgb, vec3(0.0)), vec3(2.2)) + hdr_boost;
		COLOR = vec4(linear_out, base.a);
	}
}
