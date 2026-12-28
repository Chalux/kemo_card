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

const int MAX_LASERS = 8;
uniform int laser_count = 0;
uniform vec2 laser_start[MAX_LASERS];
uniform vec2 laser_end[MAX_LASERS];
uniform float laser_half_width[MAX_LASERS];
uniform vec2 laser_phase[MAX_LASERS];
uniform vec4 laser_col[MAX_LASERS] : source_color;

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

    // 2. 镭射：起射星芒、移动波前、撞边冲击圈和收束余辉。
    vec3 lasers = vec3(0.0);
    for (int i = 0; i < MAX_LASERS; i++) {
        if (i >= laser_count) {
            break;
        }
        vec2 origin = laser_start[i] * size;
        vec2 axis = laser_end[i] * size - origin;
        float span = max(length(axis), 1.0);
        vec2 dir = axis / span;
        vec2 offset = px - origin;
        float x = dot(offset, dir);
        float y = dot(offset, vec2(-dir.y, dir.x));
        float d = abs(y);
        float sweep = laser_phase[i].x;
        float release = laser_phase[i].y;
        float front = x - span * sweep;
        bool full = laser_half_width[i] < 0.0;
        float width = full ? min(size.x, size.y) * 0.16 : max(laser_half_width[i], 2.5);
        float radius = clamp(width * 0.85, 9.0, 48.0);

        // 撞钉在事件到达时立即点亮，先以细光丝标明整条路径，再由波前覆盖。
        vec3 tint = laser_col[i].rgb;
        if (front >= 0.0 && d < 2.0) {
            lasers = max(lasers, tint * (1.0 - smoothstep(0.0, 1.8, d)) * 0.4);
        }
        // 普通束只在光带和波前附近采样噪声，八向齐射时跳过大片空白区域。
        if ((!full && d > max(width * 1.65, radius * 2.4)) || front > radius * 1.4) {
            continue;
        }
        vec3 hot = mix(tint, vec3(1.0), 0.82);
        float fade = 1.0 - release;
        float energy = fade * fade;
        float head_dist = length(vec2(front, y));
        float pulse = 1.0 - smoothstep(0.0, 0.52, release);
        float bloom = exp(-head_dist * 3.2 / radius);
        float glint = exp(-abs(front) * 0.65 - d * 1.8 / radius);
        vec3 beam = (tint * bloom * 1.65 + hot * glint * 1.8) * pulse;

        if (sweep > 0.0 && (full || d < width * 1.65)) {
            float travel = sweep + release * 2.5;
            float mask = 1.0 - smoothstep(-3.0, 3.0, front);
            float flow = noise2(vec2(x * 0.023 - travel * 8.0, y * 0.23));
            float front_light = exp(-abs(front) / max(2.0, radius * 0.16)) * pulse;
            if (full) {
                // 全屏档把亮度留给横贯盘面的波前，光幕后仍能看清撞钉。
                beam += tint * ((0.055 + 0.13 * flow) * energy * mask + front_light * 0.52);
            }
            if (d < width * 1.65) {
                float w = max(1.5, width * (1.0 - 0.84 * smoothstep(0.06, 0.95, release)));
                float r = d / w;
                float core_w = clamp(w * 0.095, 0.85, 6.0);
                float core = 1.0 - smoothstep(core_w * 0.35, core_w * 1.45, d);
                float halo = exp(-r * 3.6);
                float body = (1.0 - smoothstep(0.68, 1.06, r)) * (0.038 + flow * flow * 0.23);
                float edge = abs(d - w + (flow - 0.5) * min(w * 0.12, 3.0) * detail);
                float rim = exp(-edge * 0.88) * smoothstep(2.0, 9.0, w) * (0.18 + 0.35 * flow);
                beam += tint * (halo * 1.25 + body + rim * detail) * energy * mask;
                beam += hot * core * mask * fade * 1.65;
                beam += tint * front_light * (1.0 - smoothstep(0.6, 1.1, r));
            }
        }
        if (release > 0.0) {
            float ring_r = radius * (0.22 + 1.8 * ease_out_cubic(release));
            float ring = exp(-abs(head_dist - ring_r) * 0.75);
            beam += tint * ring * energy * detail * 0.78;
        }
        // 交叉处保留各色高光，避免反向重合的光束把整条轨迹叠成白块。
        lasers = max(lasers, beam);
    }
    out_col += lasers;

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
