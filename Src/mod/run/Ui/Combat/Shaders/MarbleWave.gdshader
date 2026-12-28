shader_type canvas_item;
render_mode unshaded, blend_mix;

// 每道活跃浪的入射和反射部分共用半径、半角、宽度与透明度。
uniform vec4 fronts[32];
uniform float time;
varying vec2 local_pos;
varying flat vec4 front;

void vertex() {
    local_pos = VERTEX;
    front = fronts[int(UV.x + 0.5)];
}

float hash(vec2 p) {
    vec3 q = fract(p.xyx * vec3(0.1031, 0.1030, 0.0973));
    q += dot(q, q.yzx + 33.33);
    return fract((q.x + q.y) * q.z);
}

float noise2(vec2 p) {
    vec2 cell = floor(p);
    vec2 f = smoothstep(vec2(0.0), vec2(1.0), fract(p));
    return mix(mix(hash(cell), hash(cell + vec2(1, 0)), f.x),
               mix(hash(cell + vec2(0, 1)), hash(cell + vec2(1, 1)), f.x), f.y);
}

// 沿弧线分格：每格水滴向前飞出后收细，随浪头一起淡出。
float spray(float arc, float lead, float t) {
    float id = floor(arc / 12.0);
    float seed = hash(vec2(id, 3.4));
    float age = fract(t * 3.5 + seed * 7.0);
    vec2 offset = vec2(mod(arc, 12.0) - 4.0 - seed * 4.0,
                       lead - age * (10.0 + 17.0 * seed));
    float size = (1.0 - age) * (1.6 + 1.8 * seed);
    return 1.0 - smoothstep(size, size + 0.85, length(offset * vec2(1.0, 0.64)));
}

void fragment() {
    float radius = front.x;
    float distance_to_center = length(local_pos);
    float depth = radius - distance_to_center;
    float u = atan(local_pos.y, max(local_pos.x, 0.001)) / front.y;
    if (abs(u) > 1.0 || depth > front.z * 2.0 || depth < -32.0) {
        discard;
    }

    float taper = sqrt(max(0.0, 1.0 - u * u));
    float width = min(front.z, radius * 0.78) * taper;
    // 用稳定的角坐标锁定水纹，避免扩张时水珠横向滑动。
    float arc = u * front.y * mix(96.0, 210.0, (front.z - 32.0) / 24.0);
    float t = time;
    float swell = sin(u * 15.0 + t * 8.0) + 0.6 * sin(u * 33.0 - t * 11.0);
    float chop = noise2(vec2(arc * 0.065, t * 5.0));
    float crest = depth + (swell * 0.058 + (chop - 0.5) * 0.16) * min(width, 20.0);
    float foam = noise2(vec2(arc * 0.32, crest * 0.26 + t * 8.0));
    float d = crest / max(width, 1.0);
    float flow = noise2(vec2(arc * 0.117 + 0.55 * swell, d * 3.5 + t * 4.8));
    float sheet = d + (flow - 0.5) * 0.27;
    float lip = crest + (foam - 0.5) * 4.0;
    float body = smoothstep(-1.2, 0.5, lip) * (1.0 - smoothstep(0.34, 1.38, sheet));

    // 深蓝尾水、透光浅滩、向内翻起的两道碎浪。
    vec3 water = mix(vec3(0.008, 0.058, 0.45), vec3(0.0, 0.46, 0.96),
                     1.0 - smoothstep(0.14, 0.76, sheet));
    water = mix(water, vec3(0.02, 0.9, 0.79), 1.0 - smoothstep(0.09, 0.43, sheet));
    float curl = (1.0 - smoothstep(0.014, 0.072, abs(sheet - 0.54))) * flow;
    float wake = (1.0 - smoothstep(0.012, 0.058, abs(d - 1.19 + swell * 0.06))) * chop;
    water += vec3(0.15, 0.84, 1.0) * (curl + wake);
    float white = 1.0 - smoothstep(1.1, 2.5 + width * 0.112, abs(crest - 1.1) + (foam - 0.5) * 6.0);
    float bubbles = smoothstep(0.62, 0.86, foam) * (1.0 - smoothstep(0.13, 0.5, d)) * body;
    float drops = spray(arc, -crest, t) * smoothstep(32.0, 102.0, radius);
    float froth = max(max(white, bubbles), drops);
    float glow = exp(-abs(crest) * 0.15);
    vec3 rgb = mix(water, vec3(1.08, 1.24, 1.34), froth);
    float alpha = max(max(body * 0.92, wake * 0.7), max(froth, glow * 0.34 * taper));
    alpha *= smoothstep(0.0, 0.39, taper) * front.w;
    COLOR = vec4(rgb, alpha);
}
