shader_type canvas_item;

// 主菜单斜向体积光束（God Rays）：从右上方向浮卡区域洒下温暖呼吸的神庙光柱。
uniform vec4 ray_color : source_color = vec4(1.22, 0.94, 0.56, 0.22);
uniform float enable_fx : hint_range(0.0, 1.0) = 1.0;

void fragment() {
	if (enable_fx < 0.5) {
		COLOR = vec4(0.0);
	} else {
		vec2 origin = vec2(0.88, -0.18);
		vec2 d = UV - origin;
		float dist = length(d);
		float angle = atan(d.y, d.x);

		float r1 = pow(0.5 + 0.5 * sin(angle * 11.0 + TIME * 0.18), 4.0);
		float r2 = pow(0.5 + 0.5 * sin(angle * 6.0 - TIME * 0.12 + 2.1), 3.0);
		float falloff = smoothstep(1.45, 0.08, dist) * smoothstep(0.0, 0.38, UV.x);
		float breath = 0.85 + 0.15 * sin(TIME * 0.55);

		float a = (r1 * 0.62 + r2 * 0.38) * falloff * breath * ray_color.a;
		COLOR = vec4(ray_color.rgb, a);
	}
}
