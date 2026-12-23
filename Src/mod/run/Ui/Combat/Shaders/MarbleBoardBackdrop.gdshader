shader_type canvas_item;
render_mode unshaded;

uniform float time = 0.0;
uniform vec2 board_size = vec2(520.0, 680.0);
uniform float heat_level = 0.0;
uniform vec4 heat_tint : source_color = vec4(0.35, 0.85, 1.0, 1.0);
uniform float compact_mode = 0.0;

uniform float gate_pulse = 0.0;
uniform float gate_x = 0.5;

uniform float void_active = 0.0;
uniform float void_floor_y = 0.85;

uniform int light_count = 0;
uniform vec2 light_pos[8];
uniform float light_radius[8];
uniform float light_strength[8];
uniform vec4 light_col[8] : source_color;

uniform vec2 ripple_pos = vec2(0.5, 0.5);
uniform float ripple_radius = 0.0;
uniform float ripple_strength = 0.0;
uniform vec4 ripple_col : source_color = vec4(1.0, 1.0, 1.0, 1.0);

float hash21(vec2 p) {
    vec3 h = fract(vec3(p.xyx) * vec3(0.1031, 0.1030, 0.0973));
    h += dot(h, h.yzx + 33.33);
    return fract((h.x + h.y) * h.z);
}

float noise2(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = hash21(i);
    float b = hash21(i + vec2(1.0, 0.0));
    float c = hash21(i + vec2(0.0, 1.0));
    float d = hash21(i + vec2(1.0, 1.0));
    return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
}

void fragment() {
    vec2 size = max(board_size, vec2(1.0));
    vec2 px = UV * size;
    float detail = 1.0 - clamp(compact_mode, 0.0, 1.0);

    // 1. 干净素雅的深靛暗哑渐变底色（让撞钉与弹珠成为唯一焦点）
    vec2 center_delta = (UV - vec2(0.5, 0.36)) * vec2(1.12, 1.0);
    float radial = length(center_delta);
    vec3 base_top = vec3(0.017, 0.017, 0.044);
    vec3 base_mid = vec3(0.012, 0.011, 0.029);
    vec3 base_deep = vec3(0.007, 0.006, 0.018);
    vec3 col = mix(base_top, base_mid, smoothstep(0.0, 0.58, radial));
    col = mix(col, base_deep, smoothstep(0.48, 1.08, radial));

    // 底部开放出口轻暗槽
    float exit_well = smoothstep(0.86, 1.0, UV.y);
    col *= (1.0 - 0.28 * exit_well);

    // 2. 柔和克制的动态点光源漫反射（无网格放大，只留下细腻隐约微光）
    vec3 lit_accum = vec3(0.0);
    for (int i = 0; i < 8; i++) {
        if (i >= light_count) {
            break;
        }
        float rad = max(light_radius[i], 8.0);
        float d = length(px - light_pos[i] * size);
        float atten = exp(-d * d / (rad * rad * 0.72));
        float wide = exp(-d / (rad * 0.95));
        lit_accum += light_col[i].rgb * (atten * 0.45 + wide * 0.16) * light_strength[i];
    }
    col += lit_accum * 0.14;

    // 3. 重击 / 合并 / 爆弹在素面底板上的极轻细涟漪
    if (ripple_strength > 0.005) {
        float rd = length(px - ripple_pos * size);
        float band = 1.0 - smoothstep(0.0, 18.0, abs(rd - ripple_radius));
        col += ripple_col.rgb * band * ripple_strength * 0.26;
    }

    // 4. 虚无能量底墙（功能指示清晰但克制不刺眼）
    if (void_active > 0.5) {
        float vy = void_floor_y * size.y;
        float dist_to_wall = px.y - vy;
        float below = smoothstep(-2.0, 10.0, dist_to_wall);
        col = mix(col, col * 0.28 + vec3(0.015, 0.006, 0.036), below * 0.82);

        float n = noise2(vec2(px.x * 0.04 + time * 1.1, px.y * 0.025 - time * 1.8));
        float wall_band = exp(-abs(dist_to_wall) / 3.6);
        float wall_aura = exp(-max(0.0, -dist_to_wall) / (18.0 + n * 12.0)) * (0.4 + 0.6 * n);
        vec3 violet = vec3(0.42, 0.25, 0.92);
        col += violet * wall_aura * (0.20 + 0.10 * detail);
        col += mix(violet, vec3(0.95, 0.88, 1.25), wall_band) * wall_band * (0.42 + 0.22 * detail);
    }

    // 5. 底部出口轻脉冲（球离盘瞬间沿底边轻微提示）
    if (gate_pulse > 0.005) {
        float dy = (1.0 - UV.y) * size.y;
        float dx = abs(UV.x - gate_x) * size.x;
        float span = mix(38.0, size.x * 0.45, 1.0 - gate_pulse);
        float horiz = exp(-(dx * dx) / (span * span * 0.45));
        float vert = exp(-dy / 16.0);
        float lip = exp(-dy / 3.0);
        vec3 gate_col = mix(vec3(0.24, 0.66, 1.05), heat_tint.rgb * 0.9, heat_level * 0.4);
        col += gate_col * (vert * 0.30 + lip * 0.52) * horiz * gate_pulse;
    }

    // 6. 安静低调的暗金属内收边（高热度仅极轻微泛暖，不再闪烁）
    float rail_l = px.x;
    float rail_r = size.x - px.x;
    float rail_t = px.y;
    float rail_d = min(min(rail_l, rail_r), rail_t);
    float inner_bevel = exp(-rail_d / (detail > 0.5 ? 7.0 : 4.0));
    float crisp_edge = 1.0 - smoothstep(0.0, 1.8, rail_d);
    vec3 rail_tint = mix(vec3(0.10, 0.11, 0.21), heat_tint.rgb * 0.45, heat_level * 0.28);
    col += rail_tint * inner_bevel * (0.10 + 0.12 * heat_level);
    col += mix(vec3(0.16, 0.18, 0.30), rail_tint * 0.95, heat_level * 0.4) * crisp_edge * 0.32;

    // 极轻的四周内阴影收口
    float vig_x = smoothstep(0.0, 0.06, UV.x) * smoothstep(0.0, 0.06, 1.0 - UV.x);
    float vig_y = smoothstep(0.0, 0.05, UV.y);
    col *= mix(0.84, 1.0, vig_x * vig_y);

    COLOR = vec4(col, 1.0);
}
