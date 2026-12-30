shader_type canvas_item;
render_mode unshaded;
#include "StrikeCommon.gdshaderinc"

// 闭合进度、撕扯进度、颌骨转角与粒子共用同一套动作。
uniform vec3 bite_pose;

// 牙根向外，尖端向内弯。返回离轮廓的距离和沿牙身的位置。
vec2 fang(vec2 p, float root, float len, float width, float hook) {
    float u = -p.y/len;
    float v = clamp(u,0.,1.);
    float x = p.x-root+hook*v*v;
    float d = max(abs(x)-width*(1.-v*v),max(-u,u-1.)*len);
    return vec2(d,x/width+.55*v);
}

vec4 jaws(vec2 p) {
    float t = max(0.,age);
    float appear = smoothstep(-.34,-.16,age);
    float windup = smoothstep(-.31,-.055,age);
    float slam = bite_pose.x;
    float release = smoothstep(.065,.20,t);
    float gap = mix(77.+windup*133.,36.,slam)+52.*release;
    // 咬紧后上下颌反向错开，拖出残焰。
    float slide = release*62.;
    // 牙尖先烧穿，颌骨的余火随后被热流拉长、卷起。
    float lift = smoothstep(.15,.61,t);
    vec2 drift = vec2(0.,lift*158.);
    float curl = sin(p.y*.027-14.*t+variation)+.43*sin(p.y*.063-20.*t+p.x*.02);
    drift.x = lift*(curl*48.+sign(p.x)*36.);
    p -= drift;
    float x = abs(p.x-sign(p.y)*slide);
    float top = step(0.,p.y);
    float jaw = gap - mix(.00145,.00023,slam)*x*x;
    float y = abs(p.y)-jaw;
    float fade = smoothstep(.29,.59,t);
    vec2 q = vec2(x*.013+variation,(abs(p.y)-gap)*.012-2.8*age);
    float mist = turbulence(q+1.9*noise_at(q*.74));
    float fine = turbulence(q*2.65+mist*1.65);
    float flow = (.64*mist+.36*fine)-.5;
    float mask = min(min(y+flow*32.,(1.+top*.57)*76.-y+flow*156.),271.-x+flow*172.);
    // 以固定噪声决定各处燃尽的时刻，避免逐帧闪烁或整片一起淡出。
    float ash = turbulence(vec2(p.x*.036+variation,p.y*.015));
    float burn = t-.095-.00044*x-.18*(ash-.5);
    float smoke = smoothstep(-13.,9.,mask)*(1.-smoothstep(.115,.233,burn));
    float embers = smoothstep(.062,.16,burn)*(1.-smoothstep(.174,.234,burn));
    float fire = smoothstep(.0,.33,flow+.24-.005*abs(y-40.));
    vec3 dark = vec3(.004,.004,.016);
    vec3 c = mix(dark, rim.rgb,fire*.8);
    c = mix(c,body.rgb,smoothstep(.62,.94,fire));
    float lip = 1.-smoothstep(0.,10.,abs(y+flow*14.));
    c += body.rgb*.75*lip;
    c = mix(c,mix(rim.rgb,body.rgb,smoothstep(.26,.68,ash)),embers);
    float a = smoke;
    // 上下颌错开，闭合时下牙嵌在两枚上牙之间。
    for (int k=0;k<2;k++) {
        bool upper = k==0;
        float root_x = abs(p.x-(upper ? slide : -slide));
        vec2 v = vec2(root_x,(upper ? p.y : -p.y)-jaw-17.);
        // 咬合时獠牙沿纵深转入对侧牙槽，避免牙尖穿过下颌。
        v.y *= 1.+slam*.89*smoothstep(109.,141.,root_x);
        vec2 tooth;
        if (upper) {
            tooth = fang(v,178.,158.,35.,42.);
            vec2 incisor = fang(v,86.,79.,29.,15.);
            vec2 inner = fang(v,29.,61.,24.,7.);
            vec2 outer = fang(v,235.,68.,18.,16.);
            if (incisor.x<tooth.x) tooth=incisor;
            if (inner.x<tooth.x) tooth=inner;
            if (outer.x<tooth.x) tooth=outer;
        } else {
            tooth = fang(v,221.,114.,25.,22.);
            vec2 lower = fang(v,117.,73.,20.,10.);
            vec2 inside = fang(v,53.,69.,22.,5.);
            if (lower.x<tooth.x) tooth=lower;
            if (inside.x<tooth.x) tooth=inside;
        }
        float d = tooth.x;
        float erosion = burn+.00087*max(0.,-v.y)-.094;
        float enamel = (1.-smoothstep(-1.,1.,d))*smoothstep(-.27,-.14,age);
        enamel *= 1.-smoothstep(-.009,.019,erosion);
        vec3 shade = mix(rim.rgb,body.rgb,smoothstep(-12.,54.,-v.y));
        shade = mix(shade,edge.rgb,smoothstep(-.48,.4,tooth.y)*.86);
        shade = mix(shade,edge.rgb,1.-smoothstep(0.,3.,abs(d)));
        shade = mix(shade,body.rgb,smoothstep(-.060,-.025,erosion));
        shade = mix(shade,edge.rgb,smoothstep(-.025,0.,erosion));
        c = mix(c,shade,enamel);
        a = max(a,enamel);
    }
    // 上颌幽火中先点亮一对斜眼。
    vec2 eye = vec2(x-106.,p.y-gap-62.);
    eye.y -= .34*eye.x;
    float iris = abs(eye.x)/63.+abs(eye.y)/14.;
    float gaze = (1.-smoothstep(-.055,.04,age))*smoothstep(-.35,-.27,age);
    float light = exp(-iris*.84)*gaze;
    c = mix(c,body.rgb,light);
    c = mix(c,edge.rgb,(1.-smoothstep(.75,.99,iris))*gaze);
    a = max(a*appear,light*2.);
    float snap = step(0.,age)*(1.-smoothstep(.024,.105,age));
    float crack = abs(p.y-42.*(noise_at(vec2(.052*p.x,variation))-0.5));
    float seam = exp(-crack/18.)*(1.-smoothstep(224.,316.,x))*snap;
    c = mix(c,body.rgb,min(1.,seam*2.));
    seam = min(1.,seam*1.75);
    c = mix(c,edge.rgb,seam);
    return vec4(c,clamp(max(a,seam),0.,1.)*(1.-fade));
}

void fragment() {
    vec2 p=(UV-target)*extent;
    p.y*=sign(extent.y)*-1.;
    float slam = bite_pose.x;
    float tear = bite_pose.y;
    float a = bite_pose.z;
    p=mat2(vec2(cos(a),sin(a)),vec2(-sin(a),cos(a)))*p;
    float scale = .78+.15*smoothstep(-.35,-.13,age)+.40*slam-.21*tear;
    p/=scale;
    p.y *= 1.+.33*slam*(1.-tear);
    if (age<-.349 || age>.59 || abs(p.x)>460. || abs(p.y)>480.) {
        COLOR=vec4(0.);
    } else {
        COLOR=quantize_pixel_vfx(jaws(p));
    }
}
