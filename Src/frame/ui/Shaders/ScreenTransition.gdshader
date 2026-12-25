shader_type canvas_item;

// 全局屏幕转场幕布：
// progress: 0 = 完全透明（显露画面）, 1 = 完全遮蔽。
// style: 0 = 像素菱形扫屏(DiamondWipe), 1 = 斜向敌袭斩切(CombatSlash), 2 = 雾感径向光圈(MistIris)
uniform float progress : hint_range(0.0, 1.0) = 0.0;
uniform int style = 0;
uniform vec4 fill_color : source_color = vec4(0.04, 0.03, 0.08, 1.0);
uniform vec4 edge_color : source_color = vec4(1.35, 0.92, 0.44, 1.0);
uniform float enable_fx : hint_range(0.0, 1.0) = 1.0;

float hash21(vec2 p) {
	p = fract(p * vec2(234.34, 435.345));
	p += dot(p, p + 34.23);
	return fract(p.x * p.y);
}

void fragment() {
	if (progress <= 0.001) {
		COLOR = vec4(0.0);
	} else if (enable_fx < 0.5) {
		COLOR = vec4(fill_color.rgb, progress);
	} else if (style == 0) {
		// 像素菱形扫屏。
		vec2 grid = vec2(20.0, 12.0);
		vec2 cell_uv = fract(UV * grid) - vec2(0.5);
		float diamond = abs(cell_uv.x) + abs(cell_uv.y);
		float sweep = (UV.x * 0.6 + UV.y * 0.4) * 0.65;
		float threshold = progress * 1.65 - sweep;
		float mask = step(diamond, threshold);
		float edge = smoothstep(threshold - 0.14, threshold, diamond) * mask;
		vec3 col = mix(fill_color.rgb, edge_color.rgb, edge * 0.85);
		COLOR = vec4(col, max(mask, edge * 0.9));
	} else if (style == 1) {
		// 斜向敌袭斩切。
		float diag = (UV.x * 0.78 + UV.y * 0.22);
		float band = abs(diag - 0.5) * 2.0;
		float open_at = 1.0 - progress;
		float cover = smoothstep(open_at - 0.03, open_at + 0.03, band);
		float edge = exp(-pow(band - open_at, 2.0) * 140.0) * progress;
		vec3 col = mix(fill_color.rgb, vec3(1.42, 0.36, 0.32), edge);
		COLOR = vec4(col, clamp(cover + edge * 0.9, 0.0, 1.0));
	} else {
		// 雾感径向光圈。
		vec2 centered = (UV - vec2(0.5)) * vec2(1.4, 1.0);
		float n = hash21(floor(UV * 28.0)) * 0.06;
		float dist = length(centered) + n;
		float open_r = (1.0 - progress) * 1.15;
		float cover = smoothstep(open_r - 0.12, open_r + 0.08, dist);
		float rim = exp(-pow(dist - open_r, 2.0) * 42.0) * progress;
		vec3 col = mix(fill_color.rgb, edge_color.rgb, rim * 0.75);
		COLOR = vec4(col, clamp(cover + rim * 0.6, 0.0, 1.0));
	}
}
