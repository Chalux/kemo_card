using Godot;
using KemoCard.Domain.Presentation;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>局部魔法演出。随机形状只生成一次，回放、倒放与离屏导出按同一时间求值。</summary>
internal sealed partial class ArcaneImpact
{
    private readonly CanvasItem _canvas;
    private readonly Texture2D _glow;
    private readonly Vector2 _size, _hit;
    private readonly float _scale;
    private readonly AttackVfx _effect;
    private readonly bool _flash;
    private readonly bool _pixelated;
    private readonly bool _steppedPalette;
    private bool Aa => !_pixelated;
    private bool IsThunder => _effect == AttackVfx.ThunderSeal;
    private readonly Color _edge, _body, _rim;
    private static readonly Color Void = new("080514");
    private readonly record struct Mote(float Angle, float Radius, float Size, float Phase);
    private readonly Mote[] _motes = new Mote[88];
    private const float ThunderHit = .32f, EclipseHit = .43f;
    private readonly record struct Bolt(float Start, float Offset, float Power, List<Vector2[]> Paths);
    private readonly Bolt[] _bolts =
    [
        new(.14f,-.32f,.68f,[]), new(.212f,.32f,.78f,[]),
        new(.27f,-.105f,.87f,[]), new(ThunderHit,.095f,1.24f,[])
    ];
    private readonly List<Vector2[]> _groundArcs = [];
    private readonly float _contact;
    internal float ContactTime => _contact;
    internal float Duration { get; }
    internal static SlashPalette DefaultPalette(AttackVfx effect) => effect switch
    {
        AttackVfx.ThunderSeal or AttackVfx.IceTornado => SlashPalette.Frost,
        AttackVfx.Eclipse or AttackVfx.ButterflyRequiem => SlashPalette.Orchid,
        AttackVfx.PhantomFang => SlashPalette.Jade,
        _ => SlashPalette.Amber
    };

    internal ArcaneImpact(CanvasItem canvas, Texture2D glow, AttackVfx effect, Vector2 size, Vector2 hit,
        float strength, bool flash, Random rng, SlashPalette? palette,
        AttackVfxPixelSettings pixel = default)
    {
        _canvas = canvas;
        _glow = glow;
        _size = size;
        _hit = hit;
        _scale = Math.Min(size.Y/720,size.X/900)*(.55f+.3f*strength);
        _flash = flash;
        _pixelated = pixel.IsPixelated;
        _steppedPalette = pixel.SteppedPalette;
        _effect = effect;
        (_contact,Duration) = effect switch
        {
            AttackVfx.ThunderSeal => (ThunderHit,1.05f),
            AttackVfx.Eclipse => (EclipseHit,.98f),
            AttackVfx.Meteor => (.30f,1.18f),
            AttackVfx.SolarPillar => (.28f,1.12f),
            AttackVfx.PhantomFang => (.35f,1.01f),
            AttackVfx.IceTornado => (.36f,1.22f),
            AttackVfx.ChainRupture => (.46f,1.16f),
            AttackVfx.ButterflyRequiem => (.40f,1.24f),
            _ => throw new ArgumentOutOfRangeException(nameof(effect))
        };
        (_edge,_body,_rim) = palette ?? DefaultPalette(effect);
        for (int i=0; i<_motes.Length; i++)
            _motes[i] = new(rng.NextSingle()*Mathf.Tau, 100+315*rng.NextSingle(),
                1+3.5f*rng.NextSingle(), rng.NextSingle());

        if (_effect == AttackVfx.Meteor) PrepareMeteor();
        if (_effect is AttackVfx.SolarPillar or AttackVfx.PhantomFang)
            PrepareShader(_effect.ToString());
        if (!IsThunder) return;
        // 从命中点反向生成主干，靠近屏幕上沿时改从画面下方引雷。
        float vertical = hit.Y < size.Y*.28f ? (size.Y-hit.Y)/_scale : -hit.Y/_scale;
        // 偏心命中时也让四道主雷从不同位置进入画面。
        float center = Mathf.Clamp(hit.X,size.X*.38f,size.X*.62f);
        foreach (var strike in _bolts)
        {
            var end = new Vector2((center-hit.X+strike.Offset*size.X)/_scale,vertical)*1.12f;
            var bolt = Fork(Vector2.Zero,end,32,56,rng);
            strike.Paths.Add(bolt);
            // 每条主干只留一条向外的短支流，避开四雷交汇处。
            var from = bolt[rng.Next(12,23)];
            var to = from+new Vector2(Math.Sign(strike.Offset)*rng.Next(68,119),-from.Y*.32f);
            strike.Paths.Add(Fork(from,to,8,16,rng));
        }
        // 贴地电痕独立于空中的主雷，向两侧延伸并逐段熄灭。
        foreach (int side in new[] { -1, 1 })
        {
            var arc = Fork(Vector2.Zero,new Vector2(side*rng.Next(375,455),rng.Next(-48,49)),32,54,rng);
            for (int i=1; i<arc.Length; i++) arc[i].Y *= .54f;
            _groundArcs.Add(arc);
        }
    }

    private static Vector2[] Fork(Vector2 a,Vector2 b,int steps,float spread,Random rng)
    {
        var points = new Vector2[steps+1];
        points[0] = a;
        points[steps] = b;
        for (int stride=steps/2; stride>0; stride/=2)
        {
            for (int i=stride; i<steps; i+=stride*2)
                points[i] = (points[i-stride]+points[i+stride])*.5f
                    + new Vector2(rng.NextSingle()*2-1,rng.NextSingle()-.5f)*spread;
            spread *= .63f;
        }
        return points;
    }

    private static Color Alpha(Color c,float a) => new(c,Mathf.Clamp(a,0,1));
    private static float Fade(float a,float b,float time) => 1-Mathf.SmoothStep(a,b,time);
    private static float Pulse(float age,float length) => age<0 ? 0 : Fade(.024f,length,age);
    private static Vector2 Dir(float angle) => Vector2.FromAngle(angle);

    private void Local(float angle=0,float aspect=1) =>
        _canvas.DrawSetTransform(_hit,angle,new Vector2(_scale,_scale*aspect));

    private void Bloom(Vector2 center,float radius,Color color,float alpha)
    {
        var half = Vector2.One*radius;
        _canvas.DrawTextureRect(_glow,new Rect2(center-half,half*2),false,Alpha(color,alpha));
    }

    private void Ring(float radius,float width,Color color,float alpha,float start=0,float sweep=Mathf.Tau)
    {
        if (alpha<=.005f || radius<1) return;
        _canvas.DrawArc(Vector2.Zero,radius,start,start+sweep,Math.Max(8,(int)(sweep*22)),Alpha(color,alpha),width,Aa);
    }

    private void Star(Vector2 p,float r,Color color)
    {
        if (_pixelated)
        {
            float arm = Math.Max(4f, r);
            float t = Math.Max(2f, r * 0.2f);
            float core = Math.Max(4f, t * 1.6f);
            _canvas.DrawRect(new Rect2(p.X - arm, p.Y - t * 0.5f, arm * 2f, t), color);
            _canvas.DrawRect(new Rect2(p.X - t * 0.5f, p.Y - arm, t, arm * 2f), color);
            _canvas.DrawRect(new Rect2(p.X - core * 0.5f, p.Y - core * 0.5f, core, core), color);
            return;
        }
        var x = Vector2.Right*r;
        var y = Vector2.Down*r;
        _canvas.DrawColoredPolygon([p-x,p+y*.14f,p+x,p-y*.14f],color);
        _canvas.DrawColoredPolygon([p-y,p+x*.14f,p+y,p-x*.14f],color);
    }

    internal void Draw(float t,Texture2D frame)
    {
        float age = t-_contact;
        bool heavy = _effect is AttackVfx.SolarPillar or AttackVfx.PhantomFang
            or AttackVfx.IceTornado or AttackVfx.ChainRupture or AttackVfx.ButterflyRequiem;
        float pose = heavy ? StrikeAge(age) : age;
        _elementShader?.SetShaderParameter("age",pose);
        if (t<=0 || t>=Duration) return;
        // 只对快照做瞬时推近与回弹。四周留出震动余量，不移动相机或界面节点。
        if (PresentationSettings.ScreenShakeEnabled)
        {
            if (heavy) StrikeRecoil(frame,age);
            else if (age>=0 && age<.15f)
            {
                float kick = Fade(0,.15f,age)*_scale;
                float zoom = (_effect is AttackVfx.Eclipse or AttackVfx.Meteor ? .095f : .055f)*kick;
                var offset = new Vector2(4*Mathf.Sin(age*112),10*Mathf.Cos(age*86))*kick;
                var margin = _size*(zoom*.5f)+Vector2.One*(10*kick);
                _canvas.DrawTextureRect(frame,new Rect2(offset-margin,_size+2*margin),false,Alpha(Colors.White,Fade(.09f,.15f,age)));
            }
        }
        float dim = .63f*Mathf.SmoothStep(0,_contact*.6f,t)*Fade(_contact+.05f,_contact+.38f,t);
        if (heavy) dim += .27f*Mathf.SmoothStep(-.085f,-.02f,age)*Fade(0,.08f,age);
        _canvas.DrawRect(new Rect2(Vector2.Zero,_size),Alpha(Void,dim));
        Local();
        switch (_effect)
        {
            case AttackVfx.ThunderSeal: Thunder(t,age); break;
            case AttackVfx.Eclipse: Eclipse(t,age); break;
            case AttackVfx.Meteor: Meteor(t,age); break;
            case AttackVfx.SolarPillar: SolarPillar(t,pose); break;
            case AttackVfx.PhantomFang: PhantomFang(t,pose); break;
            case AttackVfx.IceTornado: IceTornado(pose); break;
            case AttackVfx.ChainRupture: ChainRupture(pose,age); break;
            case AttackVfx.ButterflyRequiem: ButterflyRequiem(pose); break;
        }
        _canvas.DrawSetTransform(Vector2.Zero);
        if (_flash && !heavy && age>=0 && age<.045f)
            _canvas.DrawRect(new Rect2(Vector2.Zero,_size),Alpha(_edge,.32f*Fade(0,.045f,age)));
    }

    private void DrawBolt(Bolt bolt,float age,float impactAge)
    {
        // 先熄灭支流末端，再从高处逐段断开主干，落点保留短暂余电。
        float hot = Math.Max(Fade(.025f,.13f,age),.86f*Pulse(impactAge,.11f));
        // 末击让已有通道同时复亮，较早落下的雷先断开。
        float decay = impactAge+.46f*(ThunderHit-bolt.Start);
        Span<Color> colors = stackalloc Color[33];
        for (int i=bolt.Paths.Count-1; i>=0; i--)
        {
            var points = bolt.Paths[i];
            bool trunk = i==0;
            float width = (trunk ? 12 : 2.1f)*bolt.Power;
            float peak = trunk ? hot : Fade(.018f,.08f,age);
            if (peak>0)
            {
                _canvas.DrawPolyline(points,Alpha(_rim,.44f*peak),width*4.3f,Aa);
                _canvas.DrawPolyline(points,Alpha(_body,.94f*peak),width*1.9f,Aa);
            }
            bool visible = false;
            for (int j=0; j<points.Length; j++)
            {
                float u = (float)j/(points.Length-1);
                float delay = trunk ? .14f+.18f*(1-u) : .04f+.08f*(1-u);
                float noise = .057f*Mathf.Sin(points[j].X*.14f+i);
                float alpha = Fade(delay+noise-.07f,delay+noise+.095f,trunk ? decay : age);
                colors[j] = Alpha(_body.Lerp(_edge,peak),alpha*(.68f+.32f*peak));
                visible |= alpha>.01f;
            }
            if (visible)
                _canvas.DrawPolylineColors(points,colors[..points.Length],width*(.28f+.72f*peak),Aa);
        }
    }

    private void Blast(float age)
    {
        if (age<0 || age>=.09f) return;
        float fade = Fade(.014f,.09f,age);
        for (int i=0; i<16; i++)
        {
            var m = _motes[i];
            float angle = (i+.52f*m.Phase)*Mathf.Tau/16;
            var dir = Dir(angle);
            if (IsThunder) dir.Y = -Math.Abs(dir.Y)*.73f;
            float distance = (72+m.Radius*.48f)*(.57f+.43f*(1-Mathf.Exp(-45*age)));
            var side = dir.Orthogonal()*(m.Size*3.8f);
            var end = dir*distance;
            var root = end*(.84f*(1-fade));
            _canvas.DrawColoredPolygon([root-side,end,root+side],Alpha(_body,.82f*fade));
            _canvas.DrawLine(root,end*.89f,Alpha(_edge,fade),m.Size,Aa);
        }
    }

    private void GroundCurrent(float age,float charge,float heat)
    {
        Local(0,.32f);
        float spread = 1-Mathf.Exp(-16*Math.Max(age,0));
        float energy = charge*Fade(.045f,.38f,age);
        Bloom(Vector2.Zero,195+290*spread,_rim,energy*.88f);
        Bloom(Vector2.Zero,110+240*spread,_body,energy*(.54f+.44f*heat));
        Local();
        Span<Color> colors = stackalloc Color[33];
        foreach (var arc in _groundArcs)
        {
            // 聚电时只有落点附近亮起，末击时电流沿不规则的地面向外跑。
            float head = .23f*charge+.8f*spread;
            int count = Math.Min(arc.Length,1+(int)(head*(arc.Length-1)));
            if (count<2) continue;
            for (int j=0; j<count; j++)
            {
                float u = (float)j/(arc.Length-1);
                float fade = Fade(.03f+.15f*u,.21f+.23f*u,age);
                float alpha = charge*fade*Fade(head-.13f,head,u);
                colors[j] = Alpha(_body.Lerp(_edge,Mathf.Clamp(heat*.7f+u*.3f,0,1)),alpha);
            }
            _canvas.DrawPolylineColors(arc.AsSpan(0,count),colors[..count],2.6f+heat*2,Aa);
        }
    }

    private void Thunder(float t,float age)
    {
        float charge = Mathf.SmoothStep(0,.12f,t);
        float heat = 0;
        foreach (var bolt in _bolts)
            heat = Math.Max(heat,bolt.Power*Pulse(t-bolt.Start,.105f));
        if (age<.44f) GroundCurrent(age,charge,heat);
        foreach (var bolt in _bolts)
        {
            float elapsed = t-bolt.Start;
            if (elapsed<0 || age>.48f) continue;
            DrawBolt(bolt,elapsed,age);
        }
        if (heat>0)
        {
            Bloom(Vector2.Zero,286,_body,heat);
            Bloom(Vector2.Zero,120,_edge,heat);
        }
        foreach (var m in _motes)
        {
            if (age<0)
            {
                if (m.Size<3.4f) continue;
                float u = (t*3+m.Phase)%1;
                var p = new Vector2(Mathf.Cos(m.Angle)*m.Radius*.38f,-85*u);
                var end = p.Lerp(Vector2.Zero,.09f);
                _canvas.DrawLine(p,end,Alpha(_body,charge*Mathf.Sin(u*Mathf.Pi)),2,Aa);
                continue;
            }
            float life = .29f+.43f*m.Phase;
            if (age>=life) continue;
            var velocity = new Vector2(Mathf.Cos(m.Angle),-.3f-.7f*Math.Abs(Mathf.Sin(m.Angle)))*m.Radius;
            Vector2 Position(float a) => velocity*(1-Mathf.Exp(-11*a))+Vector2.Down*(960*a*a);
            var at = Position(age);
            float fade = Fade(life*.45f,life,age);
            _canvas.DrawLine(at,Position(Math.Max(0,age-.037f)),Alpha(_body,fade),m.Size,Aa);
            if (m.Size>3) Bloom(at,18,_rim,fade);
            _canvas.DrawCircle(at,m.Size*.65f,Alpha(_edge,fade));
        }
        Blast(age);
        if (heat>.01f)
        {
            Bloom(Vector2.Zero,66,_edge,heat);
            Star(Vector2.Zero,132*heat+1,Alpha(_edge,heat));
        }
    }

    private void Eclipse(float t,float age)
    {
        // 快速张开后加速内收，最后两帧压成亮点，爆发时立刻反向。
        float grow = 1-Mathf.Exp(-24*t);
        float pull = Mathf.Clamp((age+.16f)/.14f,0,1);
        float collapse = pull*pull*pull;
        float radius = (115+16*pull)*grow*(1-collapse);
        float spin = t*5+pull*pull*3.2f;
        float intensity = Mathf.SmoothStep(0,.07f,t)*Fade(-.026f,0,age);
        if (age<0 && collapse>0)
        {
            Bloom(Vector2.Zero,115,_body,collapse);
            Star(Vector2.Zero,42*collapse+1,Alpha(_edge,collapse));
        }
        if (radius>1)
        {
            Bloom(Vector2.Zero,radius*3.2f,_rim,intensity);
            Bloom(Vector2.Zero,radius*1.75f,_body,intensity);
            // 倾斜轨道的后半圈被暗核遮挡，前半圈掠过核面。
            Orbit(radius,spin,Mathf.Pi,intensity);
            Local();
            _canvas.DrawCircle(Vector2.Zero,radius,Void,true,-1,Aa);
            Ring(radius,10,_body,.52f*intensity);
            Ring(radius,3,_edge,intensity);
            Ring(radius*.93f,2,_rim,intensity,spin,3.8f);
            Ring(radius*1.13f,4,_body,intensity,-spin,1.65f);
            var star = Dir(-spin)*radius*1.13f;
            Bloom(star,60,_body,intensity);
            Star(star,24,Alpha(_edge,intensity));
            Orbit(radius,spin,0,intensity);
            Local();
        }
        if (age>=0)
        {
            float wave = 42+620*(1-Mathf.Exp(-18*age));
            float impact = Pulse(age,.125f);
            Bloom(Vector2.Zero,495,_rim,Pulse(age,.32f));
            Bloom(Vector2.Zero,300,_body,impact);
            Bloom(Vector2.Zero,147,_edge,impact);
            Ring(wave,32,_rim,.78f*Fade(0,.24f,age));
            Ring(wave,8,_edge,Fade(.02f,.23f,age));
            // 内圈迟一拍冲出，沿碎开的环向外甩出亮弧。
            float echo = 20+492*(1-Mathf.Exp(-11*Math.Max(0,age-.034f)));
            for (int i=0; i<6; i++)
                Ring(echo,6,_body,Fade(.06f,.35f,age),i*Mathf.Tau/6+age*2,.64f);
        }
        foreach (var m in _motes)
        {
            if (age<0)
            {
                float u = (t*1.9f+m.Phase)%1;
                // 拖迹按同一条螺线回采，随暗核同步收缩。
                Vector2 Spiral(float v) => Dir(m.Angle+spin+v*v*3.6f)
                    *(radius+(6+m.Radius*(1-v)*(1-v))*(1-collapse));
                float alpha = intensity*Mathf.Sin(Mathf.Pi*u);
                var p = Spiral(u);
                if (m.Size>3.5f) Star(p,m.Size*1.7f,Alpha(_edge,alpha));
                else
                {
                    for (int j=1; j<=4; j++)
                    {
                        var next = Spiral(Math.Max(0,u-.018f*j));
                        _canvas.DrawLine(p,next,Alpha(_body,alpha*(1-.21f*j)),m.Size*.72f,Aa);
                        p = next;
                    }
                }
            }
            else
            {
                float life = m.Size>3.7f ? .46f+.08f*m.Phase : .21f+.33f*m.Phase;
                if (age>=life) continue;
                float fade = Fade(life*.46f,life,age);
                var dir = Dir(m.Angle);
                float Distance(float a) => m.Radius*(1.25f*(1-Mathf.Exp(-19*a))+.65f*a);
                var p = dir*Distance(age);
                var tail = dir*Distance(Math.Max(0,age-.042f));
                float streak = Fade(.04f,.16f,age);
                if (streak>.03f && age>.001f)
                {
                    var mid = tail.Lerp(p,.32f);
                    var side = dir.Orthogonal()*(m.Size*1.65f*streak);
                    _canvas.DrawColoredPolygon([tail,mid+side,p,mid-side],Alpha(_rim,.78f*streak));
                }
                _canvas.DrawLine(tail,p,Alpha(_body,fade),m.Size,Aa);
                if (m.Size>3)
                {
                    Bloom(p,26,_rim,fade);
                    Star(p,2.3f*m.Size,Alpha(_edge,fade));
                }
            }
        }
        Blast(age);
        float light = Pulse(age,.105f);
        if (light>.01f)
        {
            Local(-.29f);
            var x = Vector2.Right*(628*light);
            var y = Vector2.Down*(208*light);
            _canvas.DrawColoredPolygon([-x,y*.1f,x,-y*.1f],Alpha(_edge,light));
            _canvas.DrawColoredPolygon([-y,x*.028f,y,-x*.028f],Alpha(_edge,light));
            Bloom(Vector2.Zero,95,_edge,light);
        }
    }

    private void Orbit(float radius,float spin,float start,float intensity)
    {
        Local(-.29f,.245f);
        for (int i=0; i<8; i++)
        {
            float r = radius*(1.32f+i*.18f);
            Ring(r,i<4 ? 16 : 6,i<4 ? _body : _rim,intensity*(.9f-i*.075f),start,Mathf.Pi);
            Ring(r,3,_edge,intensity*.9f,start+1.05f+Mathf.Sin(spin+i*.66f),1);
        }
    }
}
