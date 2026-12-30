shader_type canvas_item;
render_mode unshaded;
#include "StrikeCommon.gdshaderinc"

// 相对触地时间、冲击强度，由回放时间轴驱动。
uniform vec2 surge;

void fragment() {
    vec2 p = (UV-target)*extent;
    float t = max(0.,age);
    float charge = smoothstep(-.28,-.09,age);
    float heat = 1.-smoothstep(.015,.155,t);
    float fade = 1.-smoothstep(.37,.65,t);
    // 细引线定位，主光柱从画外加速下坠，前缘接地才放出横向冲击。
    float height = extent.y<0. ? -extent.y*target.y : extent.y*(1.-target.y);
    float drop = clamp(1.+age/.063,0.,1.);
    float front_y = (height+48.)*(1.-drop*drop);
    float reach = age>=0. ? 1. : smoothstep(front_y-18.,front_y+36.,p.y);
    float width = 1.4+3.*charge + reach*(59.+95.*heat)*fade;
    float x = abs(p.x);
    float y = max(p.y,0.);
    float floor_mask = smoothstep(-15.-reach*23.*fade,8.,p.y);
    float fall = 1.-smoothstep(.49,.68,t);
    float dt = surge.x;
    float wave = age>0. ? smoothstep(-.116,-.087,dt)*(1.-smoothstep(.008,.118,dt))*surge.y : 0.;
    float flight = clamp(1.+dt/.116,0.,1.);
    float descent = (height+60.)*(1.-flight*flight);
    float behind = p.y-descent;
    width += wave*(1.-smoothstep(0.,214.,abs(behind-46.)))*68.;
    vec4 col = vec4(0.);
    if (x<350. && floor_mask>0. && fall>0.) {
        // 光柱内芯先贯通，外层火流沿相反方向剥离。
        vec2 q = vec2(p.x*.042+variation,y*.0058+age*8.);
        float n = turbulence(q+noise_at(q*.6));
        float strand = noise_at(vec2(q.x*2.8,q.y*.38));
        float dist = (x + (n-.5)*width*.54)/(width+1.);
        float shine = 1.-smoothstep(.04+.31*heat*reach,.68+.16*heat*reach,dist+(strand-.5)*.37);
        float shell = (1.-smoothstep(.68,1.21,dist))*(.4+.6*n);
        float streak = pow(strand,6.)*(1.-smoothstep(.27,1.68,dist));
        float opacity = max(shine,max(shell,streak));
        vec3 c = mix(rim.rgb,body.rgb,smoothstep(.07,.68,opacity));
        c = mix(c,edge.rgb,smoothstep(.23,.82,shine+.35*heat*shell));
        float vapor = smoothstep(.31,.69,n+.15*strand-.55*(1.-fade));
        float aura = exp(-x/(24.+width))*.44*(.5+vapor)*(1.-smoothstep(245.,350.,x));
        col = vec4(c,max(opacity,aura)*charge*floor_mask*fall);
        if (age>.18) col.a *= smoothstep(.04,.35,fade+vapor-.08);
    }
    // 从柱身分离的两股光带，向上卷起并逐段熄灭。
    if (age>=0. && t<.54 && p.y>0.) {
        float r = (94.+.20*y)*(1.-exp(-28.*t))+81.*t;
        float phase = y*.016-17.*t;
        float w = max(.1,1.-t*1.7);
        float d = min(abs(p.x-r*sin(phase)),abs(p.x+r*sin(phase)));
        float ribbon = (1.-smoothstep(1.,13.*w+1.,d))*w*smoothstep(0.,80.,y)*smoothstep(y-50.,y+45.,t*3200.);
        col.rgb = mix(col.rgb, mix(body.rgb,edge.rgb,1.-smoothstep(0.,4.,d)),ribbon);
        col.a = max(col.a,ribbon);
    }
    // 落地后沿地表掀起两道灼热的冲击前缘。
    if (t>0. && t<.30 && p.y>-65. && p.y<235.) {
        float u = 1.-exp(-30.*t);
        float front = x/(380.*u+8.);
        float n = turbulence(vec2((p.x-sign(p.x)*p.y*.79)*.032+variation,p.y*.014-t*10.));
        float crest = min(224.,(1.-front)*(.23+3.1*n*n)*161.*u+11.);
        float burst = smoothstep(-13.,8.,p.y+23.-n*27.)*(1.-smoothstep(crest-26.,crest+9.,p.y));
        burst *= (1.-smoothstep(.68,1.,front))*(1.-smoothstep(.04,.26,t));
        vec3 fire = mix(rim.rgb,body.rgb,smoothstep(.16,.68,burst));
        col.rgb = mix(col.rgb,mix(fire,edge.rgb,smoothstep(.3,.96,burst*(.54+n))),burst);
        col.a = max(col.a,burst);
    }
    // 向下弯曲的亮边沿柱身俯冲，入地后向两侧摊开。
    if (wave>0. && p.y>-42.) {
        float impact = smoothstep(-.012,.056,dt);
        float span = (202.+impact*218.)*surge.y;
        float u = x/span;
        float arc = behind-(1.-impact)*u*u*86.;
        float wing = 1.-smoothstep(.58,1.,u);
        float strands = noise_at(vec2(p.x*.064+variation,behind*.006));
        float trail = smoothstep(0.,16.,arc)*(1.-smoothstep(12.,58.+186.*strands,arc));
        float crest = exp(-abs(arc)/(10.+10.*wing));
        float light = clamp((crest*1.55+trail*strands)*wing*wave,0.,1.)*smoothstep(-42.,-8.,p.y);
        vec3 fire = mix(body.rgb,edge.rgb,smoothstep(.14,.88,crest+.27*trail));
        col.rgb = mix(col.rgb,fire,light);
        col.a = max(col.a,light);
    }
    float flare = exp(-abs(p.y)/(4.+heat*10.))*exp(-x/(66.+reach*311.))*charge*fall;
    if (age<0. && drop>0.) {
        flare = max(flare,exp(-abs(p.y-front_y)/14.-x/120.)*drop);
    }
    float splash = smoothstep(-.008,0.,dt)*wave;
    flare = max(flare,min(1.,splash*exp(-abs(p.y)/17.-x/340.)));
    col.rgb = mix(col.rgb,edge.rgb,flare);
    col.a = max(col.a,flare);
    COLOR = quantize_pixel_vfx(col);
}
