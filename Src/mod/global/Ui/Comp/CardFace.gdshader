shader_type canvas_item;
render_mode skip_vertex_transform;

// 卡面主材质：挂在 CardBody 上，并通过 use_parent_material 传给卡面内全部子节点，
// 使「伪 3D 倾斜」与「光影」对整张卡（面板 / 立绘 / 文字 / 徽标）同时生效。
#include "res://Src/mod/global/Ui/Comp/card_tilt.gdshaderinc"

uniform float shade_strength = 1.0;
uniform float glare_strength = 1.0;
uniform float rim_strength = 1.0;
uniform float foil_strength = 0.0;
uniform float bevel_strength = 1.0;

void vertex() {
	vec2 uv;
	VERTEX = card_tilt_vertex((MODEL_MATRIX * vec4(VERTEX, 0.0, 1.0)).xy, uv);
	card_uv = uv;
}

void fragment() {
	// HDR 2D 下 COLOR 是线性值，直接做加减会让高光 / 镭射在暗色卡面上炸开，
	// 所以整段光影都在感知空间（gamma）里算，最后再转回线性。
	vec4 base = COLOR;
	vec3 rgb = pow(max(base.rgb, vec3(0.0)), vec3(1.0 / 2.2));
	vec2 c = card_uv - vec2(0.5);
	float lean_amount = clamp(length(tilt) * 1.6, 0.0, 1.0);

	// 静态立体感：左上受光、右下背光，边缘压暗，让卡面在静止时也有厚度。
	float bevel = dot(c, vec2(-0.7, -0.7)) * 2.0;
	vec2 edge_d = abs(c) * 2.0;
	float inner = smoothstep(0.74, 1.0, max(edge_d.x, edge_d.y));
	float lum = 1.0 + bevel_strength * bevel * 0.10 - inner * 0.16;

	// 方向性明暗：卡面朝倾斜方向的一侧更亮，背侧更暗。
	lum += shade_strength * (dot(c, tilt) * 1.1 - 0.26 * dot(tilt, tilt));

	rgb *= lum;

	// 高光带：随倾斜在卡面上扫过。
	float sweep = dot(c, vec2(0.64, -0.77)) - (tilt.x * 0.75 + tilt.y * 0.55);
	float glare = exp(-sweep * sweep * 30.0) * glare_strength * lean_amount;
	rgb += vec3(1.0, 0.98, 0.94) * glare * 0.34;

	// 轮廓光：朝向倾斜方向的一侧描亮。
	float rim = smoothstep(0.84, 1.0, max(edge_d.x, edge_d.y));
	vec2 dir = normalize(c + vec2(0.0001, 0.0001));
	float facing = clamp(dot(dir, normalize(tilt + vec2(0.0001, 0.0001))) * 0.5 + 0.5, 0.0, 1.0);
	rgb += vec3(1.0, 0.95, 0.86) * rim * rim_strength * lean_amount * mix(0.2, 1.0, facing) * 0.28;

	// 镭射：稀有度高的卡面在倾斜时泛彩虹。
	float phase = dot(c, vec2(1.7, 0.9)) * 2.6 + (tilt.x - tilt.y) * 2.2;
	vec3 foil = 0.5 + 0.5 * cos(6.28318 * (phase + vec3(0.0, 0.33, 0.67)));
	rgb += foil * foil_strength * 0.16 * (0.25 + 0.75 * lean_amount);

	COLOR = vec4(pow(max(rgb, vec3(0.0)), vec3(2.2)), base.a);
}
