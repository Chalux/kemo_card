shader_type canvas_item;
render_mode skip_vertex_transform;

/// 卡牌元素徽标：扇区颜色，最多 3 个；实际使用数量由 color_count 决定。
/// 与卡面共用同一套伪 3D 顶点变换，保证徽标跟着整张卡一起倾斜。
#include "res://Src/mod/global/Ui/Comp/card_tilt.gdshaderinc"

uniform vec4 colors[3];
/// 实际参与平分的颜色数量，范围 1–3。
uniform int color_count : hint_range(1, 3) = 1;
/// 色环旋转角度（弧度）。
uniform float rotation = 0.0;
/// 圆半径（UV 空间，0.5 为贴满方形控件的内切圆）。
uniform float radius : hint_range(0.0, 0.5) = 0.5;

void vertex() {
	vec2 uv;
	VERTEX = card_tilt_vertex((MODEL_MATRIX * vec4(VERTEX, 0.0, 1.0)).xy, uv);
	card_uv = uv;
}

void fragment() {
	vec2 centered = UV - vec2(0.5);
	float dist = length(centered);

	if (dist > radius) {
		COLOR = vec4(0.0);
		discard;
	}

	int count = clamp(color_count, 1, 3);
	float angle = atan(centered.y, centered.x) + rotation;
	// 映射到 [0, TAU)，再按扇区平分取色。
	angle = mod(angle + TAU, TAU);
	float sector = TAU / float(count);
	int index = int(angle / sector);
	index = clamp(index, 0, count - 1);

	// HDR 2D 下输出是线性值，调色板按感知空间给，所以整段在 gamma 空间里算。
	vec3 rgb = pow(max(colors[index].rgb, vec3(0.0)), vec3(1.0 / 2.2));
	// 球面高光：让元素徽标读起来是一颗有体积的宝石而不是平涂色块。
	float spec = exp(-dot(centered - vec2(-0.16, -0.18), centered - vec2(-0.16, -0.18)) * 22.0);
	rgb += vec3(spec * 0.45);
	rgb *= 1.0 - smoothstep(radius * 0.62, radius, dist) * 0.35;

	COLOR = vec4(pow(max(rgb, vec3(0.0)), vec3(2.2)), colors[index].a);
}
