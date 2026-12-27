shader_type canvas_item;

// 统一单位视觉状态材质：受击 HDR 闪白、真实透明通道剪影描边/轮廓光、护盾流光、封印去饱和与阵亡像素溶解。
// 场景里挂在 CharacterPresenter 根上时务必启用 resource_local_to_scene = true，避免池化单位互串参数。
uniform float hit_flash : hint_range(0.0, 1.0) = 0.0;
uniform vec4 rim_tint : source_color = vec4(1.0, 0.85, 0.4, 0.0);
uniform vec4 outline_color : source_color = vec4(1.0, 0.85, 0.4, 0.0);
uniform float outline_width : hint_range(0.0, 4.0) = 1.5;
uniform float shield_glow : hint_range(0.0, 1.0) = 0.0;
uniform vec4 shield_color : source_color = vec4(0.45, 0.92, 1.35, 1.0);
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
		if (outline_color.a > 0.001 && dissolve <= 0.001 && outline_width > 0.01) {
			// 在片元阶段直接采样内置 TEXTURE，避免传入自定义采样器参数时的引擎编译错误。
			vec2 px = TEXTURE_PIXEL_SIZE * outline_width;
			float neighbor_a = 0.0;
			neighbor_a = max(neighbor_a, texture(TEXTURE, UV + vec2(px.x, 0.0)).a);
			neighbor_a = max(neighbor_a, texture(TEXTURE, UV - vec2(px.x, 0.0)).a);
			neighbor_a = max(neighbor_a, texture(TEXTURE, UV + vec2(0.0, px.y)).a);
			neighbor_a = max(neighbor_a, texture(TEXTURE, UV - vec2(0.0, px.y)).a);
			vec2 d = px * 0.7071;
			neighbor_a = max(neighbor_a, texture(TEXTURE, UV + vec2(d.x, d.y)).a);
			neighbor_a = max(neighbor_a, texture(TEXTURE, UV + vec2(-d.x, d.y)).a);
			neighbor_a = max(neighbor_a, texture(TEXTURE, UV + vec2(d.x, -d.y)).a);
			neighbor_a = max(neighbor_a, texture(TEXTURE, UV + vec2(-d.x, -d.y)).a);
			neighbor_a *= COLOR.a;
			if (neighbor_a > 0.1) {
				COLOR = vec4(outline_color.rgb, outline_color.a * smoothstep(0.1, 0.6, neighbor_a));
			} else {
				COLOR = vec4(0.0);
			}
		} else {
			COLOR = vec4(0.0);
		}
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

			if (rim_tint.a > 0.001 || shield_glow > 0.001) {
				vec2 rim_px = TEXTURE_PIXEL_SIZE * 2.5;
				float a_l = texture(TEXTURE, UV - vec2(rim_px.x, 0.0)).a;
				float a_r = texture(TEXTURE, UV + vec2(rim_px.x, 0.0)).a;
				float a_u = texture(TEXTURE, UV - vec2(0.0, rim_px.y)).a;
				float a_d = texture(TEXTURE, UV + vec2(0.0, rim_px.y)).a;
				float alpha_edge = clamp(1.0 - min(min(a_l, a_r), min(a_u, a_d)), 0.0, 1.0);
				float edge_x = min(UV.x, 1.0 - UV.x);
				float edge_y = min(UV.y, 1.0 - UV.y);
				float rect_edge = 1.0 - smoothstep(0.02, 0.22, min(edge_x, edge_y));
				float inner_edge = max(alpha_edge, rect_edge * 0.35);

				if (rim_tint.a > 0.001) {
					rgb = mix(rgb, rim_tint.rgb, rim_tint.a * 0.35);
					rgb += rim_tint.rgb * inner_edge * rim_tint.a * 0.75;
				}

				if (shield_glow > 0.001) {
					float shimmer = 0.65 + 0.35 * sin(UV.y * 14.0 - TIME * 4.2);
					rgb += shield_color.rgb * inner_edge * shield_glow * shimmer * 0.65;
				}
			}

			if (hit_flash > 0.001) {
				rgb = mix(rgb, vec3(1.85, 1.85, 1.85), hit_flash);
			}

			COLOR = vec4(rgb, alpha);
		}
	}
}
