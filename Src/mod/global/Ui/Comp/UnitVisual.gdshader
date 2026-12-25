shader_type canvas_item;

// 统一单位视觉状态材质：受击 HDR 闪白、施法/出招预告描边光、封印去饱和与阵亡像素溶解。
// 场景里挂在 CharacterPresenter 根上时务必启用 resource_local_to_scene = true，避免池化单位互串参数。
uniform float hit_flash : hint_range(0.0, 1.0) = 0.0;
uniform vec4 rim_tint : source_color = vec4(1.0, 0.85, 0.4, 0.0);
uniform float desaturate : hint_range(0.0, 1.0) = 0.0;
uniform float dissolve : hint_range(0.0, 1.0) = 0.0;
uniform vec4 dissolve_edge_color : source_color = vec4(1.4, 0.65, 0.35, 1.0);
uniform float pixel_grid = 24.0;

float hash21(vec2 p) {
	p = fract(p * vec2(123.34, 456.21));
	p += dot(p, p + 45.32);
	return fract(p.x * p.y);
}

void fragment() {
	vec4 tex = texture(TEXTURE, UV) * COLOR;
	if (tex.a <= 0.001) {
		COLOR = vec4(0.0);
	} else {
		vec3 rgb = tex.rgb;
		float alpha = tex.a;

		if (dissolve > 0.001) {
			vec2 cell = floor(UV * pixel_grid);
			float n = hash21(cell);
			if (n < dissolve) {
				alpha = 0.0;
			} else if (n < dissolve + 0.12) {
				float edge = 1.0 - (n - dissolve) / 0.12;
				rgb = mix(rgb, dissolve_edge_color.rgb, edge * 0.85);
			}
		}

		if (alpha <= 0.001) {
			COLOR = vec4(0.0);
		} else {
			if (desaturate > 0.001) {
				float luma = dot(rgb, vec3(0.299, 0.587, 0.114));
				rgb = mix(rgb, vec3(luma) * vec3(0.75, 0.78, 0.88), desaturate);
			}

			if (rim_tint.a > 0.001) {
				float edge_x = min(UV.x, 1.0 - UV.x);
				float edge_y = min(UV.y, 1.0 - UV.y);
				float edge = 1.0 - smoothstep(0.02, 0.22, min(edge_x, edge_y));
				rgb = mix(rgb, rim_tint.rgb, rim_tint.a * 0.45);
				rgb += rim_tint.rgb * edge * rim_tint.a * 0.55;
			}

			if (hit_flash > 0.001) {
				rgb = mix(rgb, vec3(1.85, 1.85, 1.85), hit_flash);
			}

			COLOR = vec4(rgb, alpha);
		}
	}
}
