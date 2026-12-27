shader_type canvas_item;

// 全局弹窗景深毛玻璃遮罩：使用轻量 9-tap 圆环模糊 + 径向暗角 + 微弱颗粒感。
// 关闭「高阶光影与模糊」时自动退化为纯色暗角遮罩，不采样屏幕纹理。
uniform sampler2D screen_texture : hint_screen_texture, repeat_disable, filter_linear_mipmap;
uniform float blur_amount : hint_range(0.0, 1.0) = 1.0;
uniform float enable_blur : hint_range(0.0, 1.0) = 1.0;
uniform vec4 scrim_tint : source_color = vec4(0.04, 0.03, 0.09, 0.72);
uniform float vignette_strength : hint_range(0.0, 1.0) = 0.44;
uniform float grain_strength : hint_range(0.0, 0.08) = 0.015;

float hash12(vec2 p) {
	vec3 p3 = fract(vec3(p.xyx) * 0.1031);
	p3 += dot(p3, p3.yzx + 33.33);
	return fract((p3.x + p3.y) * p3.z);
}

void fragment() {
	vec2 centered = UV - vec2(0.5);
	float dist = length(centered) * 1.41421356;
	float vig = smoothstep(0.32, 1.12, dist) * vignette_strength;
	float grain = (hash12(FRAGCOORD.xy) - 0.5) * grain_strength;

	if (enable_blur > 0.5 && blur_amount > 0.005) {
		float radius = 3.0 * blur_amount;
		float lod = 1.4 * blur_amount;
		vec2 px = SCREEN_PIXEL_SIZE * radius;

		vec3 acc = textureLod(screen_texture, SCREEN_UV, lod).rgb * 0.20;
		acc += textureLod(screen_texture, SCREEN_UV + vec2(px.x, 0.0), lod).rgb * 0.10;
		acc += textureLod(screen_texture, SCREEN_UV - vec2(px.x, 0.0), lod).rgb * 0.10;
		acc += textureLod(screen_texture, SCREEN_UV + vec2(0.0, px.y), lod).rgb * 0.10;
		acc += textureLod(screen_texture, SCREEN_UV - vec2(0.0, px.y), lod).rgb * 0.10;
		vec2 diag = px * 0.70710678;
		acc += textureLod(screen_texture, SCREEN_UV + diag, lod).rgb * 0.10;
		acc += textureLod(screen_texture, SCREEN_UV - diag, lod).rgb * 0.10;
		acc += textureLod(screen_texture, SCREEN_UV + vec2(diag.x, -diag.y), lod).rgb * 0.10;
		acc += textureLod(screen_texture, SCREEN_UV + vec2(-diag.x, diag.y), lod).rgb * 0.10;

		float tint_mix = clamp(scrim_tint.a * (0.48 + 0.52 * blur_amount) + vig * 0.45, 0.0, 0.92);
		vec3 col = mix(acc, scrim_tint.rgb, tint_mix);
		col = max(col * (1.0 - vig * 0.35) + vec3(grain), vec3(0.0));
		COLOR = vec4(col, clamp(blur_amount * 1.15, 0.0, 1.0));
	} else {
		float alpha = clamp(scrim_tint.a * (0.65 + 0.35 * blur_amount) + vig * 0.25, 0.0, 0.94);
		vec3 col = max(scrim_tint.rgb * (1.0 - vig * 0.3) + vec3(grain * 0.5), vec3(0.0));
		COLOR = vec4(col, alpha * blur_amount);
	}
}
