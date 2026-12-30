using Godot;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

internal partial class FractureSurface : Node2D
{
    private sealed record Shard(Vector2[] Shape, Vector2[] UV, FractureFlight Path,
        float Spin, float Delay, float Tilt, float Axis, float Depth, float FallTime, float Mass);
    private readonly List<Shard> _shards = [];
    private readonly record struct Fleck(FractureFlight Path, Vector2[] Face, float Radius,
        float Delay, float Life, float Spin, float Phase, Color Tint);
    private readonly List<Fleck> _flecks = [];
    private readonly Color[] _facetColors = new Color[4];
    private readonly GradientTexture2D _glow = new()
    {
        Width = 96, Height = 96, Fill = GradientTexture2D.FillEnum.Radial,
        FillFrom = new(.5f,.5f), FillTo = new(1,.5f),
        Gradient = new Gradient
        {
            Offsets = [0f,.23f,.57f,1f],
            Colors = [Colors.White, new Color(1,1,1,.56f), new Color(1,1,1,.12f), new Color(1,1,1,0)]
        }
    };
    private readonly GradientTexture2D _steppedGlow = new()
    {
        Width = 64, Height = 64, Fill = GradientTexture2D.FillEnum.Radial,
        FillFrom = new(.5f,.5f), FillTo = new(1,.5f),
        Gradient = new Gradient
        {
            InterpolationMode = Gradient.InterpolationModeEnum.Constant,
            Offsets = [0f,.25f,.55f,.85f],
            Colors = [Colors.White, new Color(1,1,1,.58f), new Color(1,1,1,.22f), new Color(1,1,1,0)]
        }
    };
    private AttackVfxPixelSettings _pixel = AttackVfxPixelSettings.Native;
    private Texture2D ActiveGlow => _pixel.SteppedPalette ? _steppedGlow : _glow;
    private bool Aa => !_pixel.IsPixelated;
    private FractureGeometry _geometry = null!;
    private Texture2D? _frame;
    private Vector2 _hit;
    private bool _flash;
    private DimensionSlash? _slash;
    private ArcaneImpact? _magic;
    private float _time, _strength, _unit;
    private readonly Color[] _tint = new Color[1];
    private static readonly Color Ice = new("69eaff"), Violet = new("9571ff");
    internal Vector2 SizeAtCapture { get; private set; }
    private float HoldStart => _slash == null ? .18f : DimensionSlash.HoldStart;
    // 闪光和抛飞同时开始，闪光时长不参与碎片运动。
    private const float FlashTime = .038f;
    private float Hold => _slash == null ? .083f : DimensionSlash.Hold;
    private float BreakTime => HoldStart + Hold;
    private float FallDuration => _slash == null ? .70f : DimensionSlash.FallDuration;
    internal float ContactTime => _magic?.ContactTime ?? (_slash != null ? DimensionSlash.HoldStart : BreakTime);
    internal float Duration => _magic?.Duration ?? (BreakTime + FallDuration);

    internal void Prepare(Vector2 size, Vector2 hit, AttackVfx effect, float strength, bool flash, int? seed = null,
        SlashPalette? palette = null, AttackVfxPixelSettings? pixel = null)
    {
        SizeAtCapture = size;
        _hit = hit;
        _flash = flash;
        _unit = size.Y / 720;
        _strength = strength;
        _pixel = pixel ?? AttackVfxPixelSettings.Native;
        TextureFilter = _pixel.IsPixelated ? TextureFilterEnum.Nearest : TextureFilterEnum.ParentNode;
        var rng = seed.HasValue ? new Random(seed.Value) : new Random();
        if (effect is not (AttackVfx.DimensionSlash or AttackVfx.GlassShatter))
        {
            _magic = new ArcaneImpact(this,ActiveGlow,effect,size,hit,strength,flash,rng,palette,_pixel);
            return;
        }
        bool glass = effect == AttackVfx.GlassShatter;
        float Range(float a, float b) => Mathf.Lerp(a,b,rng.NextSingle());
        _geometry = new(size, hit, glass, rng);
        if (!glass)
        {
            _slash = new DimensionSlash(_geometry, size, hit, strength, flash, rng, palette ?? SlashPalette.Amber, _pixel.IsPixelated);
            return;
        }
        foreach (var poly in _geometry.Pieces)
        {
            // 按三角形面积加权，避免长窄碎片的转轴偏向顶点密集的一端。
            float area = 0;
            var pivot = Vector2.Zero;
            for (int i = 1; i < poly.Length-1; i++)
            {
                float part = Math.Abs((poly[i]-poly[0]).Cross(poly[i+1]-poly[0]))*.5f;
                area += part;
                pivot += (poly[0]+poly[i]+poly[i+1]) * (part/3);
            }
            pivot /= area;
            var away = (pivot-hit).Normalized();
            float mass = Sat(Mathf.Sqrt(area)/size.Y * 4.6f);
            float distance = Sat(pivot.DistanceTo(hit)/size.Y);
            // 小片瞬间迸射、迅速失速；中片沿切面掠过；大片保留惯性，向下翻落。
            float weight = Sat(mass + Range(-.16f,.16f));
            float delay = distance*.055f + Math.Max(0,weight-.55f)*Range(.025f,.075f);
            float speed, drag;
            if (weight < .32f)
            {
                speed = Range(2900,5100);
                drag = Range(9,18);
            }
            else if (weight < .69f)
            {
                speed = Range(1450,2600);
                drag = Range(3.6f,8.5f);
            }
            else
            {
                speed = Range(690,1340);
                drag = Range(1.6f,4.2f);
            }
            float spin = Range(.75f,2.7f)*(rng.Next(2)==0 ? -1 : 1);
            float depth = Range(-.29f,.58f)*(1-.48f*mass);
            float fallTime = (FallDuration-delay)*Range(.52f+.38f*weight,.80f+.20f*weight);
            _shards.Add(new(poly.Select(p=>p-pivot).ToArray(), poly.Select(p=>p/size).ToArray(),
                new(pivot,away,speed,drag,Range(2000,3300)), spin, delay, Range(.24f,1),
                Range(0,Mathf.Pi), depth, fallTime, mass));
        }
        _shards.Sort((a,b) => a.Depth.CompareTo(b.Depth));
        var rays = _geometry.Lines.Where(line => line.A == hit).Select(line => (line.B-hit).Normalized());
        foreach (var ray in rays)
        {
            float speed = Range(1100,2700);
            float delay = Range(0,.018f);
            int count = rng.Next(4,9);
            for (int j = 0; j < count; j++)
            {
                bool flake = j < 2;
                float radius = j == 0 ? Range(9,18) : j == 1 ? Range(4,8) : Range(1,3.2f);
                var dir = ray.Rotated(Range(-.16f,.16f));
                var path = new FractureFlight(hit,dir,speed*Range(.48f,1.24f),Range(6,11),Range(220,680));
                Vector2[] face = flake ?
                [
                    new(1, Range(-.24f,.24f)), new(Range(-.74f,.06f),Range(.34f,.76f)),
                    new(-1, Range(-.46f,.04f)), new(Range(-.35f,.54f),Range(-.6f,-.22f))
                ] : [];
                _flecks.Add(new(path,face,radius,delay+Range(0,.016f),
                    flake ? Range(.23f,.43f) : Range(.12f,.32f),Range(-12,12),Range(0,Mathf.Tau),
                    Ice.Lerp(Violet,Range(0,.62f))));
            }
        }
    }

    internal void Start(Texture2D frame)
    {
        _frame = frame;
        QueueRedraw();
    }

    internal bool Advance(float time)
    {
        float next = _magic == null && time >= HoldStart && time < BreakTime ? HoldStart : time;
        if (next == _time) return true;
        _time = next;
        QueueRedraw();
        return time < Duration;
    }

    private static float Sat(float f) => Mathf.Clamp(f,0,1);
    private static float Ease(float f) => 1 - Mathf.Pow(1-Sat(f),3);
    private static Color Alpha(Color c, float a) => new(c, Sat(a));

    public override void _Draw()
    {
        if (_frame == null) return;
        if (_magic != null)
        {
            _magic.Draw(_time,_frame);
            return;
        }
        if (_slash != null)
        {
            _slash.Draw(this, _frame, ActiveGlow, _time);
            return;
        }
        float t = _time - BreakTime;
        var bounds = new Rect2(Vector2.Zero,SizeAtCapture);
        if (t < 0)
        {
            DrawTextureRect(_frame, bounds, false);
            DrawRefraction();
            DrawRect(bounds,Alpha(new Color("100e32"), .16f * Ease(_time/.07f)));
        }
        else
        {
            float dim = .96f*(1-Mathf.SmoothStep(.14f,.62f,t));
            DrawRect(bounds,Alpha(new Color("06051b"),dim));
            DrawShards(t);
        }

        DrawCracks(t);
        if (t >= 0) DrawImpact(t);
        else Star(_hit, 1-Ease(_time/.13f));
        if (_flash && t >= 0 && t < FlashTime)
            DrawRect(bounds,Alpha(new Color("d2f7ff"),.39f*_strength*(1-t/FlashTime)));
    }

    private float CrackRadius => Sat(_time/HoldStart)*_hit.Max(SizeAtCapture-_hit).Length();

    private void DrawRefraction()
    {
        foreach (var s in _shards)
        {
            float amount = Sat((CrackRadius - s.Path.Origin.DistanceTo(_hit))/(110*_unit));
            if (amount <= 0) continue;
            // 保持拼合，避免裂纹蓄力时就出现碎块错位。
            DrawSetTransform(s.Path.Origin);
            _tint[0] = new Color(.82f+.18f*s.Tilt, .94f, 1, amount);
            DrawPolygon(s.Shape,_tint,s.UV,_frame);
            if (s.Spin > .5f)
                DrawColoredPolygon(s.Shape,Alpha(Ice, .14f*amount*s.Spin));
        }
        DrawSetTransform(Vector2.Zero);
    }

    private void DrawShards(float elapsed)
    {
        foreach (var s in _shards)
        {
            float t = Math.Max(0,elapsed-s.Delay);
            float flight = t/s.FallTime;
            if (flight >= 1) continue;
            float fade = 1-Mathf.SmoothStep(.58f,1,flight);
            // 从原位以最大初速出发，积分各自的指数阻力。起飞前位移和转角均为零。
            float burst = 1-Mathf.Exp(-s.Path.Drag*t);
            var pos = s.Path.Position(t,_strength,_unit);

            float spin = s.Spin * (1.25f-.72f*s.Mass) * _strength;
            float angle = spin * (.30f*burst + t*.68f);
            float tilt = (t + burst*.095f) * (3.2f+7*s.Tilt) * (1.25f-.65f*s.Mass);
            float zoom = 1+s.Depth*(.78f*burst+.22f*flight);
            float facing = Mathf.Cos(tilt);
            var transform = new Transform2D(angle+s.Axis, pos)
                * new Transform2D(0, new Vector2(zoom*facing,zoom),0,Vector2.Zero)
                * new Transform2D(-s.Axis, Vector2.Zero);
            DrawSetTransformMatrix(transform);
            float light = .92f - .32f*(1-Math.Abs(facing));
            _tint[0] = new Color(light,light,Mathf.Min(1,light+.12f),fade);
            DrawPolygon(s.Shape, _tint, s.UV, _frame);
            float glint = Mathf.Pow(Math.Abs(Mathf.Sin(tilt*1.5f)),12);
            float rim = fade * (.42f+.58f*(1-Ease(t/.32f))+.5f*glint);
            if (glint > .02f)
                DrawColoredPolygon(s.Shape,Alpha(Ice,fade*glint*.48f));
            for (int i=0; i<s.Shape.Length; i++)
            {
                var a = s.Shape[i];
                var b = s.Shape[(i+1)%s.Shape.Length];
                DrawLine(a,b,Alpha(i%2==0 ? Ice : Violet,rim),1.5f*_unit,Aa);
                if (i == 0) DrawLine(a,a.Lerp(b,.46f),Alpha(Colors.White,rim),2.2f*_unit,Aa);
            }
        }
        DrawSetTransform(Vector2.Zero);
    }

    private void DrawCracks(float t)
    {
        if (t>.045f) return;
        float radius = CrackRadius;
        float fade = 1-Sat(t/.045f);
        foreach (var (a,b) in _geometry.Lines)
        {
            float start = a.DistanceTo(_hit);
            if (start>=radius) continue;
            var end = a.MoveToward(b,radius-start);
            float width = _unit*(.8f+1.55f*(1-Sat(start/SizeAtCapture.Y)));
            var normal = (b-a).Normalized().Orthogonal();
            DrawLine(a,end,Alpha(new Color("0b1332"),fade),width*2.45f,Aa);
            DrawLine(a+normal*width,end+normal*width,Alpha(Ice,.82f*fade),width,Aa);
            DrawLine(a,end,Alpha(Colors.White,.86f*fade),.74f*width,Aa);
        }
    }

    private void Star(Vector2 p,float power)
    {
        if (power*_unit*_strength < .06f) return;
        float r = _unit*power*_strength;
        if (_pixel.IsPixelated)
        {
            float px = _pixel.PixelScale;
            Vector2 Snap(Vector2 v) => new(MathF.Round(v.X / px) * px, MathF.Round(v.Y / px) * px);
            var sp = Snap(p);
            float armH = Math.Max(px * 4f, MathF.Round(100f * r / px) * px);
            float armV = Math.Max(px * 3f, MathF.Round(68f * r / px) * px);
            float thick = Math.Max(px, MathF.Round(6f * r / px) * px);
            DrawRect(new Rect2(sp.X - armH, sp.Y - thick * 0.5f, armH * 2f, thick), Alpha(Ice, 0.72f * power));
            DrawRect(new Rect2(sp.X - thick * 0.5f, sp.Y - armV, thick, armV * 2f), Alpha(Ice, 0.72f * power));
            DrawRect(new Rect2(sp.X - armH * 0.7f, sp.Y - px * 0.5f, armH * 1.4f, px), Alpha(Colors.White, power));
            DrawRect(new Rect2(sp.X - px * 0.5f, sp.Y - armV * 0.7f, px, armV * 1.4f), Alpha(Colors.White, power));
            float core = Math.Max(px * 2f, thick * 1.8f);
            DrawRect(new Rect2(sp.X - core * 0.5f, sp.Y - core * 0.5f, core, core), Alpha(Colors.White, power));
            return;
        }
        for (int i=6;i>0;i--) DrawCircle(p,17*r*i,Alpha(Ice,.085f*power));
        DrawCircle(p,13*r,Alpha(Ice,.6f*power));
        for (int i=0;i<4;i++)
        {
            var d = Vector2.FromAngle(i*Mathf.Pi/4+.16f)*r;
            var n = d.Orthogonal()*6;
            d *= i%2==0 ? 115 : 46;
            DrawColoredPolygon([p-d,p+n,p+d,p-n],Alpha(Colors.White,power));
        }
    }

    private void Glow(Vector2 center, float radius, Color tint)
    {
        var extent = Vector2.One*radius;
        DrawTextureRect(ActiveGlow,new Rect2(center-extent,extent*2),false,tint);
    }

    private void DrawImpact(float t)
    {
        float core = 1-Ease(t/.16f);
        if (core > .01f)
        {
            float radius = (44+56*core)*_unit*_strength;
            Glow(_hit,radius*1.3f,Alpha(Ice,core));
            Glow(_hit,radius*.52f,Alpha(Colors.White,core));
        }
        foreach (var f in _flecks)
        {
            float age = t-f.Delay;
            if (age < 0 || age >= f.Life) continue;
            float u = age/f.Life;
            float fade = 1-Mathf.SmoothStep(.18f,1,u);
            var pos = f.Path.Position(age,_strength,_unit);
            float r = f.Radius*_unit*(1-.52f*u);
            if (f.Face.Length == 0)
            {
                DrawCircle(pos,r,Alpha(f.Tint.Lerp(Colors.White,.65f),fade*.85f),true,-1,Aa);
                continue;
            }
            float facing = Math.Abs(Mathf.Sin(f.Phase+age*f.Spin*1.7f));
            float glint = Mathf.Pow(facing,16);
            float angle = f.Path.Direction.Angle()+f.Spin*age*.65f;
            DrawSetTransform(pos,angle,new Vector2(r,r*(.45f+.55f*facing)));
            // 亮度集中在朝外的断面，背光侧渐隐。翻转只改变反光，不改变弹道。
            _facetColors[0] = Alpha(Colors.White,fade);
            _facetColors[1] = Alpha(f.Tint.Lerp(Colors.White,glint),fade*.93f);
            _facetColors[2] = Alpha(Violet,fade*.19f);
            _facetColors[3] = Alpha(f.Tint,fade*(.22f+.55f*glint));
            DrawPolygon(f.Face,_facetColors);
            DrawSetTransform(Vector2.Zero);
        }
    }
}
