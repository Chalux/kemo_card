shader_type canvas_item;

// 街机风回合切换横幅光带：深靛渐变底带 + 上下 HDR 细线 + 入场斜向速度扫光。
// 在感知空间（gamma）计算后转回线性输出，适配 HDR 2D 辉光。
uniform vec4 accent_color : source_color = vec4(0.95, 0.72, 0.30, 1.0);
uniform float sweep_progress : hint_range(0.0, 1.0) = 0.0;
uniform float enable_fx : hint_range(0.0, 1.0) = 1.0;

void fragment() {
	float horiz_fade = smoothstep(0.0, 0.18, UV.x) * smoothstep(0.0, 0.18, 1.0 - UV.x);
	float vert_center = 1.0 - abs(UV.y - 0.5) * 2.0;

	vec3 base_srgb = vec3(0.055, 0.040, 0.110);
	float base_alpha = (0.76 + 0.14 * vert_center) * horiz_fade;

	vec3 accent_srgb = pow(max(accent_color.rgb, vec3(0.0)), vec3(1.0 / 2.2));
	float line_top = 1.0 - smoothstep(0.02, 0.075, UV.y);
	float line_bot = 1.0 - smoothstep(0.02, 0.075, 1.0 - UV.y);
	float edge_line = max(line_top, line_bot) * horiz_fade;

	vec3 rgb = mix(base_srgb, accent_srgb, edge_line * 0.85);
	vec3 hdr_boost = vec3(0.0);

	if (enable_fx >= 0.5) {
		float sweep_pos = mix(-0.3, 1.3, sweep_progress);
		float band = (UV.x * 0.86 + UV.y * 0.14) - sweep_pos;
		float sweep = exp(-band * band * 48.0) * horiz_fade * (1.0 - abs(sweep_progress * 2.0 - 1.0));
		rgb += accent_srgb * sweep * 0.35;
		hdr_boost = accent_color.rgb * (edge_line * 0.55 + sweep * 0.45);
	}

	float alpha = max(base_alpha, edge_line * 0.95);
	vec3 linear_out = pow(max(rgb, vec3(0.0)), vec3(2.2)) + hdr_boost;
	COLOR = vec4(linear_out, alpha * COLOR.a);
}
