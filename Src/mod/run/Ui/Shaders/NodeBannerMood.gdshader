shader_type canvas_item;

// RunNodeDlg 顶部氛围横幅：按节点类型切换光幕情绪，向下平滑淡出不干扰正文阅读。
// mood_mode: 0 = 事件(秘紫星雾), 1 = 商店(暖灯摇曳), 2 = 明牌奖励(金色放射光芒)
uniform int mood_mode = 0;
uniform float enable_fx : hint_range(0.0, 1.0) = 1.0;

void fragment() {
	float v_fade = smoothstep(1.0, 0.12, UV.y);
	if (enable_fx < 0.5) {
		vec3 flat_col = mood_mode == 1 ? vec3(0.35, 0.22, 0.08)
			: mood_mode == 2 ? vec3(0.14, 0.32, 0.20)
			: vec3(0.20, 0.12, 0.36);
		COLOR = vec4(flat_col, v_fade * 0.22);
	} else {
		vec2 p = vec2((UV.x - 0.5) * 2.2, UV.y * 1.15);
		float radial = smoothstep(1.5, 0.0, length(p));
		vec3 col = vec3(0.0);
		float alpha = 0.0;

		if (mood_mode == 0) {
			float swirl = 0.5 + 0.5 * sin(atan(p.y + 0.2, p.x) * 3.0 + TIME * 0.55 - length(p) * 3.5);
			col = mix(vec3(0.42, 0.22, 0.78), vec3(0.88, 0.56, 1.25), swirl * radial);
			alpha = (0.16 + 0.24 * swirl * radial) * v_fade;
		} else if (mood_mode == 1) {
			float flicker = 0.88 + 0.12 * sin(TIME * 4.7) * sin(TIME * 2.3 + 1.1);
			float lantern = exp(-dot(p - vec2(0.0, 0.15), p - vec2(0.0, 0.15)) * 1.45) * flicker;
			col = mix(vec3(0.75, 0.36, 0.10), vec3(1.28, 0.92, 0.42), lantern);
			alpha = (0.14 + 0.32 * lantern) * v_fade;
		} else {
			float rays = pow(0.5 + 0.5 * sin(atan(p.y + 0.25, p.x) * 10.0 - TIME * 0.4), 3.0);
			col = mix(vec3(0.28, 0.75, 0.48), vec3(1.28, 1.06, 0.48), rays * 0.65 + radial * 0.35);
			alpha = (0.16 + 0.28 * radial * (0.45 + 0.55 * rays)) * v_fade;
		}

		COLOR = vec4(col, alpha);
	}
}
