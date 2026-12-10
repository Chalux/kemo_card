// 卡牌伪 3D：根节点与所有 use_parent_material 子节点共用同一套顶点变换，
// 使整张卡作为一个平面绕自身中心做 3D 旋转 + 透视投影。
//
// 子节点各自的 MODEL_MATRIX 已经包含宿主给的位移 / 旋转 / 缩放（含 offset transform），
// 所以这里把世界坐标换算回 CardBody 的本地坐标做倾斜，再换回世界坐标输出：
// 宿主怎么摆卡都不会破坏卡面内部比例，tilt 为 0 时变换严格等于恒等。
//
// 注意：着色器语言不允许在辅助函数里给 varying 赋值，所以 uv 通过 out 参数回传，
// 由调用方在 vertex() 里写入 card_uv。
uniform vec2 tilt = vec2(0.0);
/// CardBody 视觉全局变换的 X 轴 / Y 轴（含缩放）与原点。
uniform vec2 card_ax = vec2(1.0, 0.0);
uniform vec2 card_ay = vec2(0.0, 1.0);
uniform vec2 card_origin = vec2(0.0);
/// 卡面本地尺寸（设计尺寸）。
uniform vec2 card_size = vec2(160.0, 208.0);
uniform float tilt_angle = 0.40;
uniform float tilt_distance = 2.4;

varying vec2 card_uv;

vec2 card_tilt_vertex(vec2 world, out vec2 uv) {
	vec2 rel = world - card_origin;
	vec2 p = vec2(
		dot(rel, card_ax) / max(dot(card_ax, card_ax), 0.000001),
		dot(rel, card_ay) / max(dot(card_ay, card_ay), 0.000001));
	uv = p / card_size;

	vec2 c = p - card_size * 0.5;
	float ax = tilt.x * tilt_angle;
	float ay = tilt.y * tilt_angle;
	float cx = cos(ax);
	float sx = sin(ax);
	float cy = cos(ay);
	float sy = sin(ay);
	// 先绕 X 轴再绕 Y 轴，z 为朝向观察者的深度。
	float y1 = c.y * cy;
	float z1 = c.y * sy;
	float x2 = c.x * cx + z1 * sx;
	float z2 = -c.x * sx + z1 * cx;
	float dist = max(card_size.y * tilt_distance, 1.0);
	float f = dist / max(dist - z2, 1.0);
	vec2 q = vec2(x2, y1) * f + card_size * 0.5;

	return card_origin + card_ax * q.x + card_ay * q.y;
}
