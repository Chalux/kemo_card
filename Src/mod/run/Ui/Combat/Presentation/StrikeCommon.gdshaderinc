// 与预览的绝对时间同步，禁止用 TIME，确保倒放与导出的形状一致。
uniform float age;
uniform vec2 target;
uniform vec2 extent;
uniform float variation;
uniform vec4 edge : source_color;
uniform vec4 body : source_color;
uniform vec4 rim : source_color;

float hash2(vec2 p) {
    vec3 h = fract(vec3(p.xyx)*vec3(.1031,.1030,.0973));
    h += dot(h,h.yzx+33.33);
    return fract((h.x+h.y)*h.z);
}

float noise_at(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    f = f*f*(3.0-2.0*f);
    return mix(mix(hash2(i),hash2(i+vec2(1,0)),f.x),
               mix(hash2(i+vec2(0,1)),hash2(i+1.0),f.x),f.y);
}

float turbulence(vec2 p) {
    mat2 m = mat2(vec2(1.75,1.07), vec2(-1.07,1.75));
    return .57*noise_at(p)+.28*noise_at(m*p)+.15*noise_at(m*m*p);
}

