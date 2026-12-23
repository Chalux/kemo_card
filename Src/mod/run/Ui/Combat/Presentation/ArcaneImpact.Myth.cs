using Godot;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

internal sealed partial class ArcaneImpact
{
    // 抛物线两端收尖，法线固定在弦的垂线方向，弧度较大时也不会交叉。
    private void Plume(Vector2 a,Vector2 bend,Vector2 b,float width,Color color)
    {
        if (color.A<.005f || width<.1f) return;
        var chord = b-a;
        if (chord.LengthSquared()<1) return;
        // 合翼压扁翅室时，限制控制点沿弦的投影，防止轮廓折返。
        float along = (bend-a).Dot(chord)/chord.LengthSquared();
        bend += chord*(Mathf.Clamp(along,.1f,.9f)-along);
        var side = chord.Normalized().Orthogonal()*width;
        const int steps = 12;
        var shape = new Vector2[steps*2];
        shape[0] = a;
        shape[steps] = b;
        for (int i=1; i<steps; i++)
        {
            float u = (float)i/steps;
            var p = a.Lerp(bend,u).Lerp(bend.Lerp(b,u),u);
            var offset = side*(4*u*(1-u));
            shape[i] = p+offset;
            shape[steps*2-i] = p-offset;
        }
        _canvas.DrawColoredPolygon(shape,color);
    }

    private void IceTornado(float age)
    {
        float rise = Mathf.SmoothStep(-.36f,-.035f,age);
        float punch = Pulse(age,.145f);
        float time = Math.Max(0,age);
        float scatter = 1-Mathf.Exp(-8*time);
        float fade = Fade(.12f,.55f,time);
        float spin = age*17+scatter*4;
        float growth = Mathf.SmoothStep(-.29f,-.036f,age);
        const float fullHeight = 385, baseY = 152;
        float height = Mathf.Lerp(58,fullHeight,growth)+12*punch+scatter*9;
        float foot = baseY-115*Mathf.SmoothStep(.29f,.59f,time);
        float width = .55f+.45f*rise+.36f*punch+scatter*.24f;

        // 涡心随高度偏转，越靠近风眼的上沿，螺旋半径越大。
        Vector2 Axis(float h) => new(53*h*Mathf.Sin(spin*.47f+h*5),foot-h*height);
        static float Radius(float h) => 21+209*h*h+51*h;
        float opacity = rise*fade;
        Local(.08f);
        Bloom(Axis(.52f),371,_rim,opacity*.81f);
        if (opacity>.005f)
        {
            // 贴地雪尘逆着涡心收束，标出风柱的着地点。
            for (int i=0; i<3; i++)
            {
                float u = (i/3f+1+age*1.82f)%1;
                float r = 36+(1-u)*(167+135*punch);
                var c = Axis(0);
                float mist = Mathf.Sin(u*Mathf.Pi)*opacity;
                Plume(c+new Vector2(-r,0),c+new Vector2(0,r*.32f),c+new Vector2(r,-8),
                    7,Alpha(_body,mist));
                Plume(c+new Vector2(-r,0),c+new Vector2(0,-r*.26f),c+new Vector2(r,-8),
                    3,Alpha(_edge,mist*.72f));
            }
            // 先画背风面和冰雾，再用明亮的迎风面遮住背侧的冰晶。
            for (int i=0; i<7; i++)
            {
                float h = (i+.45f)/7;
                float r = Radius(h)*width;
                var p = Axis(h);
                Bloom(p,92+r,_body,opacity*.43f);
                Plume(p+new Vector2(-r,r*.19f),p+new Vector2(0,-r*.49f),
                    p+new Vector2(r,-r*.19f),16+h*17,Alpha(_rim,opacity*.72f));
            }
            Plume(Axis(0),Axis(.44f)+Vector2.Left*55,Axis(1),39*width,Alpha(_body,opacity*.74f));
        }

        for (int layer=0; layer<2; layer++)
        {
            if (layer==1 && opacity>.005f)
            {
                for (int i=0; i<8; i++)
                {
                    float h = (i/8f+1.4f+age*1.12f+scatter*.26f)%1;
                    float r = Radius(h)*width;
                    float a = rise*Fade(.08f+.17f*h,.33f+.22f*h,time)
                        *Mathf.SmoothStep(0,.09f,h)*Fade(.83f,1,h);
                    float wave = Mathf.Sin(spin+i*2);
                    var p = Axis(h);
                    var left = p+new Vector2(-r*(1.14f+.13f*wave),r*.23f+19);
                    var right = p+new Vector2(r*(1.14f-.13f*wave),-r*.34f-19);
                    var bend = p+new Vector2(wave*r*.37f,r*.32f);
                    float w = (13+h*19)*(1+.3f*punch+.22f*wave);
                    if (i%2==0)
                    {
                        var curl = right+new Vector2(26+23*wave,-38);
                        Plume(left+Vector2.Left*48,bend+Vector2.Down*96,curl,6,Alpha(_body,a));
                    }
                    Plume(left,bend,right,w,Alpha(_rim,a));
                    Plume(left,bend+Vector2.Up*w,right,w*.62f,Alpha(_body,a));
                    Plume(left,bend+Vector2.Up*w*1.76f,right,w*.23f,Alpha(_edge,a));
                    Plume(left+Vector2.Down*13,bend+Vector2.Down*39,right,3,Alpha(_edge,a*.8f));
                }
            }

            for (int i=0; i<_motes.Length; i++)
            {
                var m = _motes[i];
                float h = age<0 ? (m.Phase+1+age*.74f)%1 : m.Phase;
                float angle = m.Angle+(age<0 ? spin*(.82f+.36f*m.Phase) : 0);
                float z = Mathf.Sin(angle);
                if ((z<0 ? 1 : 0)!=layer) continue;
                float life = .39f+.46f*m.Phase;
                float a = rise*Fade(life*.41f,life,time);
                if (a<.01f) continue;
                Vector2 p;
                float orbit = .85f+m.Radius*.0016f;
                var radial = new Vector2(Mathf.Cos(angle),.21f*z);
                if (age<0)
                {
                    p = Axis(h)+radial*(Radius(h)*width*orbit);
                    p.X += Mathf.Cos(angle)*m.Radius*(1-growth);
                    a *= Mathf.SmoothStep(0,.09f,h)*Fade(.88f,1,h);
                }
                else
                {
                    // 爆开后按各自的切线飞离涡心，脱离风柱后受重力牵引。
                    var origin = new Vector2(53*h*Mathf.Sin(h*5),baseY-h*fullHeight)+radial*(Radius(h)*orbit);
                    var velocity = new Vector2(-z*1.28f+.5f*radial.X,-.25f-h*.41f);
                    p = origin+velocity*m.Radius*scatter+Vector2.Down*(time*time*859);
                }
                if (i%3==0)
                {
                    float turn = -.49f+z*.69f+time*(i%2==0 ? 10 : -8);
                    var x = Dir(turn)*((13+m.Size*6)*(1+.4f*punch));
                    var y = x.Orthogonal()*.27f;
                    _canvas.DrawPolygon([p-x,p+y,p+x,p-y],[Alpha(_rim,a),Alpha(_edge,a),Alpha(_body,a),Alpha(_rim,a)]);
                    _canvas.DrawLine(p-x,p+x,Alpha(_edge,a),1.7f,true);
                }
                else
                {
                    var v = new Vector2(-z*6,-2)*m.Size;
                    if (age<0) _canvas.DrawLine(p-v,p,Alpha(_body,a),m.Size*.71f,true);
                    if (i%5==0) Star(p,m.Size*3,Alpha(_edge,a));
                    else _canvas.DrawCircle(p,m.Size*.77f,Alpha(_edge,a));
                }
            }
        }
        if (punch>.001f)
        {
            Local(.08f,.29f);
            Ring(85+449*scatter,16*punch,_body,punch);
            Ring(98+449*scatter,5*punch,_edge,punch);
            Bloom(Vector2.Zero,388,_edge,punch);
            Local(.08f);
            if (_flash) Star(Vector2.Zero,204*punch,Alpha(_edge,punch));
        }
    }

    private const float ChainImpactTime = .032f;

    private static float ChainAngle(int arm) =>
        (arm%2==0 ? .52f : -.66f)+(arm>=2 ? Mathf.Pi : 0);

    // 用未顿帧的时间控制黑白冲击帧。只在断裂的一瞬间翻转明暗。
    private void ChainImpact(float reach,float elapsed)
    {
        _canvas.DrawSetTransform(Vector2.Zero);
        _canvas.DrawRect(new Rect2(Vector2.Zero,_size),Void);
        Local();
        var visible = new Rect2(Vector2.Zero,_size).Grow(54*_scale);
        for (int arm=0; arm<4; arm++)
        {
            float angle = ChainAngle(arm);
            var d = Dir(angle);
            var n = d.Orthogonal();
            _canvas.DrawColoredPolygon([d*86,n*36+d*219,d*reach,d*233-n*28],_rim);
            for (int i=0; 125+i*47<reach; i++)
            {
                var p = d*(125+47*i);
                if (!visible.HasPoint(_hit+p*_scale)) break;
                Link(p,angle,i%2==0 ? 1 : .25f,1,true);
            }
        }
        for (int i=0; i<24; i++)
        {
            var m = _motes[i];
            var d = Dir(Mathf.Tau*i/24+.15f*m.Phase);
            var side = d.Orthogonal()*(8+m.Size*5);
            var end = d*(126+m.Radius*(i%3==0 ? 1.38f : .42f));
            _canvas.DrawColoredPolygon([d*22,d*87+side,end,d*87-side],i%3==1 ? _body : _edge);
        }
        _canvas.DrawCircle(Vector2.Zero,95,_edge);
        // 断扣分成两半，在亮芯里留一条锯齿状的暗缝。
        float gap = elapsed<ChainImpactTime*.5f ? 0 : 15;
        _canvas.DrawColoredPolygon([new(-63,-153),new(18+gap,-47),new(-9+gap,-10),new(45+gap,4),
            new(21+gap,36),new(84,158),new(-19-gap,40),new(-1-gap,17),new(-48-gap,6),new(-13-gap,-44)],Void);
    }

    // 交替显示正面和侧面链节，亮边只落在金属的一侧。
    private void Link(Vector2 center,float angle,float depth,float alpha,bool impact=false,bool broken=false)
    {
        var axis = Dir(angle);
        var side = axis.Orthogonal()*depth;
        var loop = new Vector2[broken ? 14 : 17];
        for (int i=0; i<loop.Length; i++)
        {
            float a = Mathf.Tau*(i+(broken ? 1 : 0))/16;
            loop[i] = center+axis*(34*Mathf.Cos(a))+side*(17*Mathf.Sin(a));
        }

        _canvas.DrawPolyline(loop,Alpha(Void,alpha),16,true);
        if (impact)
        {
            _canvas.DrawPolyline(loop,_edge,10,true);
            return;
        }
        _canvas.DrawPolyline(loop,Alpha(_rim,alpha),11,true);
        _canvas.DrawPolyline(loop,Alpha(_body,alpha),6,true);
        _canvas.DrawLine(loop[10],loop[13],Alpha(_edge,alpha),3,true);
        _canvas.DrawLine(loop[1],loop[3],Alpha(_edge,alpha),2,true);
    }

    private void ChainRupture(float age,float elapsed)
    {
        float reach = _size.Length()/_scale;
        if (_flash && elapsed>=0 && elapsed<ChainImpactTime)
        {
            ChainImpact(reach,elapsed);
            return;
        }
        float tension = Mathf.SmoothStep(-.21f,-.047f,age);
        float snap = Pulse(age,.16f);
        float fade = Fade(.095f,.27f,age);
        float time = Math.Max(0,age);
        var visible = new Rect2(Vector2.Zero,_size).Grow(54*_scale);
        Bloom(Vector2.Zero,165+260*snap,_rim,tension*fade);
        for (int arm=0; arm<4; arm++)
        {
            float angle = ChainAngle(arm);
            var d = Dir(angle);
            var n = d.Orthogonal();
            float wind = Mathf.SmoothStep(-.46f+(arm%2)*.092f,-.27f+(arm%2)*.092f,age);
            if (wind<=0) continue;
            float slack = 1-tension;
            // 断开的链头立刻获得最大速度，随后沿链身传递横向摆动。
            float kick = (arm%2==0 ? 1 : -1)*92*snap*(1-Mathf.Exp(-36*time));
            float dist = reach*(1-wind*wind)+slack*45+(1-Mathf.Exp(-7*time))*Math.Max(830,reach*.69f);
            if (dist>reach || fade<=0) continue;
            // 绷紧时弧度迅速归零，断口先弹开，余波沿链条向画外传播。
            float along = 0;
            for (int i=0; along+dist<reach; i++)
            {
                float r = 34+along+dist;
                float step = along/47;
                float wave = step*.34f+age*13;
                float bend = slack*wind*82*Mathf.Sin(wave)+kick*Mathf.Cos(step*.42f-43*time);
                // 按曲线弧长排布链节，拐弯时也保持咬合。
                float slope = (slack*wind*82*.34f*Mathf.Cos(wave)-kick*.42f*Mathf.Sin(step*.42f-43*time))/47;
                along += 47/Mathf.Sqrt(1+slope*slope);
                var p = d*r+n*bend;
                if (!visible.HasPoint(_hit+p*_scale)) continue;
                if (i==0 && time>0 && snap>.01f)
                {
                    var tail = p-d*(dist*.76f);
                    Plume(tail,p-d*69+n*36,p,18*snap,Alpha(_body,snap));
                    Bloom(p,96,_edge,snap);
                }
                Link(p,(d+n*slope).Angle(),i%2==0 ? 1 : .25f,fade,broken:i==0 && time>0);
                if (age>-.17f && age<0)
                {
                    float light = Mathf.Exp(-Math.Abs(r+age*5000)/92);
                    Bloom(p,74,_edge,light);
                }
            }
        }
        float charge = Mathf.SmoothStep(-.29f,-.18f,age);
        if (age<0)
        {
            float r = charge*(101-34*tension);
            if (r<1) return;
            // 镶在扣环中的菱形红宝石，在崩断前向内收缩。
            Local(.17f+.42f*Fade(-.28f,0,age));
            Ring(r,24,Void,charge);
            Ring(r,13,_body,charge);
            Ring(r+6,3,_edge,charge);
            for (int i=0; i<4; i++)
            {
                var d = Dir(i*Mathf.Pi*.5f);
                var n = d.Orthogonal();
                _canvas.DrawPolygon([d*r*1.52f,(d+n*.27f)*r,d*r*.56f,(d-n*.27f)*r],
                    [_edge,_body,_rim,_body]);
            }
            var x = Vector2.Right*r*.44f;
            var y = Vector2.Up*r*.77f;
            _canvas.DrawPolygon([x,y,-x,-y],[_rim,_edge,_body,Void]);
            Star(Vector2.Zero,4+41*tension,_edge);
            return;
        }
        Local(-.07f);
        float spread = 1-Mathf.Exp(-24*time);
        Ring(62+spread*413,39*snap+1,_rim,snap);
        Ring(65+spread*421,9*snap+1,_edge,snap);
        if (snap>.01f)
        {
            Bloom(Vector2.Zero,232,_body,snap);
            for (int i=0; i<14; i++)
            {
                var m = _motes[i];
                var d = Dir(Mathf.Tau*i/14+.16f*m.Phase);
                float r = (245+m.Radius)*spread;
                var mid = d*r*.55f;
                var side = d.Orthogonal()*(m.Size*5*snap);
                var tail = d*r*(1-snap)*.45f;
                _canvas.DrawColoredPolygon([tail,mid+side,d*r,mid-side],Alpha(_edge,snap));
            }
            if (_flash) Star(Vector2.Zero,193*snap,Alpha(_edge,snap));
        }
        for (int i=0; i<_motes.Length; i++)
        {
            var m = _motes[i];
            float life = .35f+m.Phase*.34f;
            if (time>=life) continue;
            float a = Fade(life*.46f,life,time);
            var d = Dir(m.Angle);
            var p = d*(58+spread*m.Radius*1.54f)+Vector2.Down*(time*time*1070);
            if (i<10)
            {
                Link(p,m.Angle+time*(i%2==0 ? 18 : -22),.22f+.78f*Math.Abs(Mathf.Cos(13*time+i)),a,broken:true);
            }
            else
            {
                var v = d*(m.Size*(4+32*(1-spread)));
                _canvas.DrawLine(p-v,p,Alpha(_body,a),m.Size,true);
                _canvas.DrawCircle(p,m.Size*.9f,Alpha(_edge,a));
            }
        }
    }

    private void Butterfly(Vector2 center,float angle,float size,float flap,float alpha,bool detailed)
    {
        var up = Dir(angle-Mathf.Pi*.5f)*size;
        var right = up.Orthogonal()*flap;
        var ink = Alpha(Void.Lerp(_rim,.25f),alpha);
        var bright = Alpha(_edge,alpha);
        var mid = Alpha(_body,alpha);
        for (int sign=-1; sign<=1; sign+=2)
        {
            var x = right*sign;
            Vector2 P(float u,float v) => center+x*u+up*v;
            var tip = P(1,.88f);
            if (!detailed)
            {
                _canvas.DrawPolygon([center,P(.35f,.63f),tip,P(.75f,.17f),P(.38f,-.06f)],
                    [ink,mid,bright,mid,ink]);
                _canvas.DrawPolygon([center,P(.5f,-.04f),P(.62f,-.32f),P(.31f,-.6f)],
                    [ink,mid,bright,mid]);
                continue;
            }
            // 燕尾、外缘缺口和透亮的翅室。合翼时所有纹路共用同一投影。
            _canvas.DrawColoredPolygon([center,P(.22f,.34f),P(.65f,.72f),P(.96f,.91f),tip,
                P(.93f,.54f),P(.8f,.28f),P(.69f,.21f),P(.71f,.14f),P(.56f,.03f),
                P(.68f,-.18f),P(.62f,-.33f),P(.54f,-.37f),P(.52f,-.49f),P(.4f,-.5f),
                P(.56f,-.92f),P(.28f,-.57f),P(.17f,-.52f),P(.06f,-.31f)],ink);
            Plume(center,P(.51f,.69f),P(.96f,.9f),size*.024f*flap,bright);
            Plume(P(.05f,.015f),P(.38f,.51f),P(.86f,.74f),size*.079f*flap,mid);
            Plume(P(.05f,.015f),P(.38f,.37f),P(.78f,.48f),size*.066f*flap,Alpha(_rim,alpha));
            Plume(P(.04f,0),P(.32f,.19f),P(.65f,.21f),size*.06f*flap,mid);
            Plume(P(.045f,-.02f),P(.3f,.02f),P(.56f,-.17f),size*.078f*flap,mid);
            Plume(P(.045f,-.04f),P(.22f,-.53f),P(.5f,-.79f),size*.067f*flap,mid);
            Plume(P(.16f,-.14f),P(.28f,-.4f),P(.48f,-.35f),size*.105f*flap,Alpha(_rim,alpha));
            Plume(P(.19f,-.17f),P(.34f,-.34f),P(.42f,-.32f),size*.047f*flap,bright);
            for (int i=0; i<5; i++)
                _canvas.DrawCircle(P(.88f-.065f*i,.58f-.12f*i),size*(.012f+i*.003f)*flap,bright);
            Plume(P(0,.08f),P(.03f,.31f),P(.16f,.36f),size*.006f,bright);
        }
        _canvas.DrawLine(center-up*.24f,center+up*.13f,bright,size*.039f,true);
    }

    private void ButterflyRequiem(float age)
    {
        float emerge = Mathf.SmoothStep(-.40f,-.23f,age);
        float open = Mathf.SmoothStep(-.37f,-.10f,age);
        float clap = Mathf.SmoothStep(-.063f,0,age);
        float hit = Pulse(age,.155f);
        float t = Math.Max(0,age);
        Local(-.12f);
        Bloom(Vector2.Zero,260+225*open,_rim,emerge*Fade(.08f,.48f,t));
        if (age<0)
        {
            float span = .08f+.92f*open-.92f*clap;
            float size = 121+159*emerge+46*clap;
            Butterfly(Vector2.Zero,0,size,span,emerge,true);
            Bloom(Vector2.Zero,76+145*clap,_body,emerge);
            Star(Vector2.Zero,20+91*clap,Alpha(_edge,emerge));
        }
        else if (hit>.002f)
        {
            // 翅尖合拢后从接缝处炸开一朵弧形花冠。
            float reach = 1-Mathf.Exp(-62*t);
            for (int i=0; i<10; i++)
            {
                var d = Dir(i*Mathf.Tau/10+t*3);
                var end = d*(reach*(i%2==0 ? 410 : 286));
                var bend = end*.49f+d.Orthogonal()*121;
                Plume(Vector2.Zero,bend,end,49*hit,Alpha(_rim,hit));
                Plume(Vector2.Zero,bend,end*.94f,34*hit,Alpha(_body,hit));
                Plume(Vector2.Zero,bend*.49f,end*.42f,13*hit,Alpha(_edge,hit));
            }
            Bloom(Vector2.Zero,118,_edge,hit);
            if (_flash)
            {
                var x = Vector2.Right*19;
                var y = Vector2.Up*(348*hit);
                _canvas.DrawColoredPolygon([x,y,-x,-y],Alpha(_edge,hit));
            }
        }
        for (int i=0; i<_motes.Length; i++)
        {
            var m = _motes[i];
            var d = Dir(m.Angle);
            if (age<0)
            {
                float u = (m.Phase+emerge*.4f+open*.54f)%1;
                var p = d.Rotated(u*.68f)*(34+400*(1-u));
                _canvas.DrawCircle(p,m.Size,Alpha(_edge,emerge*Mathf.Sin(u*Mathf.Pi)));
                continue;
            }
            float elapsed = t-m.Phase*.088f;
            float life = .45f+.28f*m.Phase;
            if (elapsed<=0 || elapsed>=life) continue;
            float u2 = elapsed/life;
            float a = Fade(.39f,1,u2);
            float flight = 1-Mathf.Exp(-8*elapsed);
            float spin = m.Angle+elapsed*(i%2==0 ? 1.22f : -1.22f);
            var path = Dir(spin);
            var pos = path*(flight*(m.Radius+76))+Vector2.Up*(elapsed*elapsed*470);
            if (i%4==0)
            {
                float size = (11+m.Size*6)*Mathf.SmoothStep(0,.095f,elapsed)*a;
                if (size<1) continue;
                float flap = .14f+.86f*Math.Abs(Mathf.Cos(24*elapsed+m.Angle));
                Bloom(pos,size*2.1f,_rim,a);
                Butterfly(pos,spin+Mathf.Pi*.5f,size,flap,a,false);
            }
            else
            {
                var side = path.Orthogonal();
                var v = (path*(2+18*(1-flight))+side*3)*m.Size;
                Plume(pos-v,pos+side*m.Size*3,pos+v,m.Size*1.32f*a,Alpha(i%3==1 ? _body : _edge,a));
            }
        }
    }
}
