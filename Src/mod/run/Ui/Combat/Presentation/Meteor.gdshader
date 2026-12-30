shader_type canvas_item;
render_mode unshaded;

// 全部动画使用演出时间，预览倒放和离屏导出复用同一火焰形状。
uniform float age;
uniform vec2 target;
uniform vec2 extent;
uniform vec2 incoming;
uniform float variation;
uniform vec4 edge : source_color;
uniform vec4 body : source_color;
uniform vec4 rim : source_color;
uniform float pixel_step = 0.0;

vec4 quantize_pixel_vfx(vec4 col) {
    if (pixel_step < 0.5) return col;
    if (col.a < 0.14) return vec4(0.0);
    float a = ceil(clamp(col.a, 0.0, 1.0) * 3.0) / 3.0;
    vec3 rgb = floor(clamp(col.rgb, 0.0, 2.0) * 5.0 + 0.5) / 5.0;
    return vec4(rgb, a);
}

float hash(vec2 p) {
    vec3 q = fract(vec3(p.xyx)*vec3(.1031,.1030,.0973));
    q += dot(q,q.yzx+33.33);
    return fract((q.x+q.y)*q.z);
}

float noise2(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    f = f*f*(3.0-2.0*f);
    return mix(mix(hash(i),hash(i+vec2(1,0)),f.x),
               mix(hash(i+vec2(0,1)),hash(i+1.0),f.x),f.y);
}

float clouds(vec2 p) {
    mat2 turn = mat2(vec2(1.76,1.17),vec2(-1.17,1.76));
    float n = .54*noise2(p);
    p = turn*p;
    n += .27*noise2(p);
    p = turn*p;
    n += .13*noise2(p);
    return n+.06*noise2(turn*p);
}

vec3 flame(float h) {
    vec3 c = mix(rim.rgb*.36,rim.rgb,smoothstep(.04,.19,h));
    c = mix(c,body.rgb,smoothstep(.31,.42,h));
    return mix(c,edge.rgb,smoothstep(.62,.74,h));
}

vec4 comet(vec2 p) {
    vec2 axis = normalize(incoming);
    float t = 1.0+age/.30;
    vec2 d = p-incoming*(1.0-t*t);
    vec2 q = vec2(dot(d,vec2(-axis.y,axis.x)),dot(d,axis));
    float r = length(q);
    float tail = max(0.0,q.y);
    float v = tail/555.0;
    if (abs(q.x)>185.0 || q.y < -144.0 || v>1.15) { return vec4(0.0); }
    vec2 flow = vec2(q.x*.019,(q.y-t*560.0)*.006)+variation;
    float f = clouds(flow+1.6*noise2(flow*1.4));
    float h = 1.14-length(vec2(q.x,min(0.0,q.y)))/103.0-v*1.18
              +(f-.5)*(.48+min(1.0,v*4.0)*1.5);
    float alpha = smoothstep(.0,.08,h);
    vec3 c = flame(h);
    // 旋转焦壳在迎风面剥落，内部裂缝透出熔光。
    float a = age*8.0;
    vec2 uv = mat2(vec2(cos(a),sin(a)),vec2(-sin(a),cos(a)))*q/57.0;
    float crust = clouds(uv*2.1+variation);
    float shell = r/57.0+.52*(crust-.5);
    float cracks = 1.0-smoothstep(.008,.052,abs(crust-.48));
    vec3 rock = mix(rim.rgb*.065,rim.rgb*.55,smoothstep(.38,.93,shell));
    rock = mix(rock,body.rgb,cracks*.94);
    c = mix(c,rock,1.0-smoothstep(.91,1.0,shell));
    return vec4(c,alpha);
}

vec4 eruption(vec2 p) {
    float a = age;
    float spread = 1.0-.76*exp(-18.0*a);
    vec2 center = vec2(0.0,35.0+89.0*spread+235.0*a);
    vec2 radius = vec2(66.0+197.0*spread,52.0+154.0*spread);
    vec2 d = (p-center)/radius;
    float r = length(d);
    if (r>1.62 || p.y < -52.0 || a>.8) { return vec4(0.0); }
    // 从爆心径向卷出，在顶部上升。冷烟与火核使用同一组侵蚀轮廓。
    vec2 flow = d*2.05-vec2(0,2.35*a)+variation;
    vec2 bend = vec2(noise2(flow*1.6),noise2(flow*1.6+5.8))-.5;
    float f = clouds(flow+1.46*bend);
    float g = clouds(2.17*flow+bend*1.74-vec2(0,a*3.4));
    float tongues = sin(atan(d.y,d.x+.0001)*9.0+f*4.0+variation)*.15;
    float density = .97-r+(f-.5)*1.26+(g-.5)*.52+tongues;
    density -= smoothstep(.22,.76,a)*(.6+1.65*(1.0-g));
    density -= smoothstep(.30,.57,a)*smoothstep(.37,.58,g)*.84;
    float alpha = smoothstep(-.08,.06,density)*smoothstep(-52.0,-3.0,p.y);
    float heat = .87+.34*density-1.92*a-.41*d.y-.38*r+(g-.5)*1.58;
    float glow = 1.0-smoothstep(.16,.48,a);
    vec3 ash = mix(vec3(.012,.006,.023),rim.rgb*.24+.018,f*f);
    vec3 c = mix(ash,flame(heat),smoothstep(.04,.14,heat)*glow);
    c += rim.rgb*.68*glow*(1.0-smoothstep(.01,.09,density));
    return vec4(c,alpha*(1.0-smoothstep(.38,.78,a)));
}

void fragment() {
    vec2 p = (UV-target)*extent;
    if (age<0.0) {
        COLOR = quantize_pixel_vfx(comet(p));
    } else {
        COLOR = quantize_pixel_vfx(eruption(p));
    }
}

