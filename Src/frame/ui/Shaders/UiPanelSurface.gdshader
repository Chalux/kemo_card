shader_type canvas_item;

// 通用 UI 面板微光材质：延续 CardFace.gdshader 的感知空间光影语言。
// 在 StyleBoxFlat 之上叠加克制的斜角明暗、边缘暗纹、流光镶边与鼠标局部金属反光。
uniform float bevel_strength : hint_range(0.0, 2.0) = 0.75;
uniform float lattice_strength : hint_range(0.0, 0.2) = 0.04;
uniform float border_sheen : hint_range(0.0, 2.0) = 0.55;
uniform vec2 mouse_uv = vec2(0.5, 0.5);
uniform float mouse_active : hint_range(0.0, 1.0) = 0.0;
uniform vec4 accent_color : source_color = vec4(1.0, 0.82, 0.48, 1.0);
uniform float enable_fx : hint_range(0.0, 1.0) = 1.0;

void fragment() {
	vec4 base = COLOR;
	if (enable_fx < 0.5 || base.a < 0.001) {
		COLOR = base;
	} else {
		vec3 rgb = pow(max(base.rgb, vec3(0.0)), vec3(1.0 / 2.2));
		vec3 accent_srgb = pow(max(accent_color.rgb, vec3(0.0)), vec3(1.0 / 2.2));
		vec2 c = UV - vec2(0.5);

		// 左上暖光 / 右下冷影斜角厚度。
		float bevel = dot(c, vec2(-0.7071, -0.7071)) * 2.0;
		float lum = 1.0 + bevel_strength * bevel * 0.075;
		rgb *= lum;

		// 极淡菱形晶格暗纹，仅在边缘区域显现，保证正文阅读清晰。
		float edge_dist = max(abs(c.x), abs(c.y)) * 2.0;
		float edge_fade = smoothstep(0.35, 0.98, edge_dist);
		vec2 grid = abs(fract((UV * vec2(18.0, 12.0)) + vec2(0.5)) - vec2(0.5));
		float diamond = smoothstep(0.42, 0.49, grid.x + grid.y);
		rgb += accent_srgb * diamond * edge_fade * lattice_strength;

		// 细边框缓慢流光 + 鼠标靠近时的局部镀金高光。
		float rim = smoothstep(0.92, 1.0, edge_dist);
		float angle = atan(c.y, c.x);
		float shimmer = 0.5 + 0.5 * sin(angle * 2.0 - TIME * 0.85);
		float rim_ambient = rim * border_sheen * (0.14 + 0.22 * shimmer);

		float d2 = dot(UV - mouse_uv, UV - mouse_uv);
		float mouse_glow = exp(-d2 * 16.0) * mouse_active;
		float rim_mouse = rim * mouse_glow * 0.65;
		float surface_mouse = mouse_glow * 0.055;

		rgb += accent_srgb * (rim_ambient + rim_mouse + surface_mouse);

		// 轻微提亮最热点进 HDR 区间，配合环境 Bloom 形成柔和镶边反光。
		vec3 linear_out = pow(max(rgb, vec3(0.0)), vec3(2.2));
		linear_out += accent_color.rgb * rim_mouse * 0.28;
		COLOR = vec4(linear_out, base.a);
	}
}
