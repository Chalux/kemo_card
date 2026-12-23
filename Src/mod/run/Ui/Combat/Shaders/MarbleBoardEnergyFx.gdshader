shader_type canvas_item;
render_mode blend_add, unshaded;

uniform float time = 0.0;
uniform vec2 board_size = vec2(520.0, 680.0);
uniform float compact_mode = 0.0;
uniform float overdrive = 0.0;
uniform vec4 overdrive_col : source_color = vec4(1.0, 0.78, 0.35, 1.0);

uniform int bomb_count = 0;
uniform vec2 bomb_pos[6];
uniform float bomb_radius[6];
uniform float bomb_progress[6];
uniform vec4 bomb_col[6] : source_color;

uniform int laser_count = 0;
uniform vec2 laser_start[4];
uniform vec2 laser_end[4];
uniform float laser_half_width[4];
uniform float laser_progress[4];
uniform float laser_sweep[4];
uniform vec4 laser_col[4] : source_color;

float hash21(vec2 p) {
    vec3 h = fract(vec3(p.xyx) * vec3(0.1031, 0.1030, 0.0973));
    h += dot(h, h.yzx + 33.33);
    return fract((h.x + h.y) * h.z);
}

float noise2(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(
        mix(hash21(i), hash21(i + vec2(1.0, 0.0)), f.x),
        mix(hash21(i + vec2(0.0, 1.0)), hash21(i + vec2(1.0, 1.0)), f.x),
        f.y);
}

float fbm(vec2 p) {
    mat2 m = mat2(vec2(1.72, 1.05), vec2(-1.05, 1.72));
    return 0.56 * noise2(p) + 0.29 * noise2(m * p) + 0.15 * noise2(m * m * p);
}

float ease_out_cubic(float t) {
    float inv = 1.0 - clamp(t, 0.0, 1.0);
    return 1.0 - inv * inv * inv;
}

float segment_distance(vec2 p, vec2 a, vec2 b, out float along_t) {
    vec2 ab = b - a;
    float denom = max(dot(ab, ab), 0.0001);
    along_t = clamp(dot(p - a, ab) / denom, 0.0, 1.0);
    return length(p - (a + ab * along_t));
}

void fragment() {
    vec2 size = max(board_size, vec2(1.0));
    vec2 px = UV * size;
    float detail = 1.0 - clamp(compact_mode, 0.0, 1.0);
    vec3 out_col = vec3(0.0);

    // 1. 等离子爆弹：HDR 白热核心 + 湍流熔岩火团 + 超音速双层激波环
    for (int i = 0; i < 6; i++) {
        if (i >= bomb_count) {
            break;
        }
        float t = clamp(bomb_progress[i], 0.0, 1.0);
        if (t >= 1.0) {
            continue;
        }
        vec2 center = bomb_pos[i] * size;
        float radius = max(bomb_radius[i], 12.0);
        vec2 dvec = px - center;
        float d = length(dvec);
        float max_front = radius * ease_out_cubic(min(1.0, t * 2.15));
        if (d > max_front + 36.0) {
            continue;
        }

        float fade = 1.0 - t;
        float fade2 = fade * fade;
        vec3 base_c = bomb_col[i].rgb;
        float ang = atan(dvec.y, dvec.x);
        float n = fbm(vec2(ang * 3.0 + float(i) * 2.7, d / max(radius * 0.28, 12.0) - t * 5.2));
        float ember = smoothstep(0.22 + t * 0.52, 0.85, n);

        // 内核白热闪爆（触发 HDR Bloom）
        float core_r = radius * (0.42 + 0.16 * n) * max(0.0, 1.0 - t * 2.6);
        float core = exp(-(d * d) / max(core_r * core_r * 0.35, 16.0)) * max(0.0, 1.0 - t * 1.9);
        out_col += vec3(1.9, 1.65, 1.25) * core;

        // 等离子火团（随时间从中心向外裂解成余烬）
        float fire_mask = (1.0 - smoothstep(max_front * 0.35, max_front, d)) * smoothstep(0.0, max_front * 0.35 + 1.0, d + radius * 0.12 * (1.0 - t));
        float inner_fill = (1.0 - smoothstep(0.0, max(max_front, 1.0), d)) * (0.38 + 0.62 * ember);
        vec3 plasma = mix(base_c * 0.85, vec3(1.35, 0.92, 0.35), clamp(ember * 0.75 + (1.0 - t) * 0.35, 0.0, 1.0));
        out_col += plasma * (fire_mask * 0.42 + inner_fill * 0.34) * fade2;

        // 双层锐利激波环（外橙金 + 内白亮）
        float ring_w = mix(11.0, 3.0, t) * (0.7 + 0.3 * detail);
        float outer_ring = exp(-abs(d - max_front) / max(ring_w, 1.5));
        float crisp_ring = exp(-abs(d - max_front) / max(ring_w * 0.28, 1.0));
        float inner_front = radius * ease_out_cubic(min(1.0, t * 2.65)) * 0.68;
        float inner_ring = exp(-abs(d - inner_front) / max(ring_w * 0.35, 1.0)) * max(0.0, 1.0 - t * 1.45);
        out_col += base_c * outer_ring * fade * 0.95;
        out_col += vec3(1.65, 1.42, 0.95) * (crisp_ring * fade + inner_ring * 0.8);
    }

    // 2. 湍流镭射光束 / 全盘能量光幕
    for (int i = 0; i < 4; i++) {
        if (i >= laser_count) {
            break;
        }
        float t = clamp(laser_progress[i], 0.0, 1.0);
        if (t >= 1.0) {
            continue;
        }
        float sweep = clamp(laser_sweep[i], 0.0, 1.0);
        float fade = (1.0 - t) * (1.0 - t);
        vec3 base_c = laser_col[i].rgb;
        vec2 a = laser_start[i] * size;
        vec2 b = laser_end[i] * size;
        vec2 head = mix(a, b, ease_out_cubic(sweep));

        float along = 0.0;
        float dist = segment_distance(px, a, head, along);
        vec2 dir = normalize(b - a + vec2(0.0001, 0.0));
        float total_len = max(length(b - a), 1.0);
        float axial_coord = dot(px - a, dir);
        vec2 perp = vec2(-dir.y, dir.x);
        float signed_d = dot(px - a, perp);

        float hw = laser_half_width[i];
        bool is_full = hw <= 0.0;
        float beam_hw = is_full ? max(size.x, size.y) * 0.6 : max(hw, 6.0);

        if (is_full) {
            float sweep_mask = 1.0 - smoothstep(length(head - a) - 24.0, length(head - a) + 32.0, axial_coord);
            float stripe = fbm(vec2(signed_d * 0.032, axial_coord * 0.012 - time * 10.0));
            out_col += base_c * (0.20 + 0.28 * stripe) * fade * sweep_mask;
        }

        if (sweep > 0.001) {
            // 沿束轴高速流动的等离子条纹
            float streak = fbm(vec2(axial_coord * 0.016 - time * 16.0, signed_d * 0.09 + float(i) * 3.1));
            float outer_field = exp(-(dist * dist) / max(beam_hw * beam_hw * 0.42, 16.0));
            float core_hw = is_full ? max(8.0, min(size.x, size.y) * 0.028) : clamp(beam_hw * 0.20, 3.0, 14.0);
            float core = exp(-(dist * dist) / max(core_hw * core_hw * 0.48, 4.0));

            out_col += base_c * outer_field * (0.55 + 0.55 * streak) * fade;
            out_col += mix(base_c, vec3(1.85, 1.85, 1.95), 0.78) * core * (1.0 - t) * 1.45;

            // 双侧约束电弧边界（仅有限宽激光）
            if (!is_full) {
                float edge_offset = beam_hw * (0.86 - 0.34 * t) + (streak - 0.5) * 8.0 * detail;
                float edge_line = exp(-abs(abs(signed_d) - edge_offset) / 2.2);
                float end_mask = step(-4.0, axial_coord) * (1.0 - smoothstep(length(head - a) - 4.0, length(head - a) + 16.0, axial_coord));
                out_col += mix(base_c, vec3(1.4), 0.45) * edge_line * end_mask * fade * 0.9;
            }
        }

        // 前沿扫掠耀斑
        float head_d = length(px - head);
        float flare = exp(-head_d / (is_full ? 42.0 : max(beam_hw * 0.55, 18.0)));
        out_col += mix(base_c, vec3(1.9, 1.9, 2.0), 0.65) * flare * fade * 1.3;
    }

    // 3. 高连击过载边焰（收窄并克制亮度，保持盘面常态干净）
    if (overdrive > 0.01 && detail > 0.01) {
        float edge_d = min(min(px.x, size.x - px.x), px.y);
        if (edge_d < 24.0) {
            float n = fbm(vec2(px.x * 0.045, px.y * 0.045 + time * 3.2));
            float flame = exp(-edge_d / (5.0 + 10.0 * n * overdrive)) * (0.45 + 0.55 * n);
            out_col += overdrive_col.rgb * flame * overdrive * 0.22 * detail;
        }
    }

    // 防极端叠爆把屏幕彻底洗白，同时保留足够 HDR 空间触发泛光
    out_col = min(out_col, vec3(2.8));
    COLOR = vec4(out_col, 1.0);
}
