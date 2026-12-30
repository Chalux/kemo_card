using Godot;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>裂缝高光、断面主色、余光。播放和导出共用同一份配色。</summary>
public readonly record struct SlashPalette(Color Edge, Color Body, Color Glow)
{
    public static readonly SlashPalette Amber = new(new("fff7d6"), new("ffb135"), new("ff4233"));
    public static readonly SlashPalette Frost = new(new("ecffff"), new("4deaff"), new("3860ff"));
    public static readonly SlashPalette Orchid = new(new("fff1ff"), new("f987ff"), new("8c36ff"));
    public static readonly SlashPalette Jade = new(new("f3ffe0"), new("5bffc0"), new("009492"));
    public static readonly SlashPalette VoidNeon = new(new("fff5ff"), new("26e5f5"), new("f037d8"));
}

/// <summary>空间断裂。错位、定格、断面飞散均由同一组切线和绝对时间求值。</summary>
internal sealed class DimensionSlash
{
    internal const float HoldStart = .41f;
    internal const float Hold = .10f;
    internal const float FallDuration = .74f;
    private static readonly float[] Starts = [.012f, .074f, .119f, .212f, .302f];
    private readonly SlashPalette _palette;
    private readonly Color _ink;
    private readonly record struct Rift(Vector2 Start, Vector2 End, Vector2 Axis, float Time, float Weight);
    private readonly record struct Panel(Vector2[] Shape, Vector2[] Uv, bool[] Cuts,
        FractureFlight Path, float Delay, float Spin, float Tilt, float Axis, float Life);
    private readonly record struct Ember(FractureFlight Path, float Delay, float Life, float Size);
    private readonly List<Rift> _rifts = [];
    private readonly List<Panel> _panels = [];
    private readonly List<Ember> _embers = [];
    private readonly Vector2 _hit, _axis, _normal;
    private readonly Rect2 _bounds;
    private readonly float _unit, _strength;
    private readonly bool _flash, _aa;
    private readonly Color[] _tint = new Color[1];

    internal DimensionSlash(FractureGeometry geometry, Vector2 size, Vector2 hit,
        float strength, bool flash, Random rng, SlashPalette palette, bool pixelated = false)
    {
        _bounds = new Rect2(Vector2.Zero,size);
        _hit = hit;
        _unit = size.Y/720f;
        _strength = strength;
        _flash = flash;
        _aa = !pixelated;
        _palette = palette;
        _ink = new Color("0b081b").Lerp(palette.Glow,.065f);
        float Range(float lo,float hi) => Mathf.Lerp(lo,hi,rng.NextSingle());

        // 裂隙延伸至屏幕外，两侧的光点按可见长度分布。
        for (int i = 0; i < geometry.Lines.Count; i++)
        {
            var (a,b) = geometry.Lines[i];
            var dir = (b-a).Normalized();
            var mid = (a+b)*.5f;
            float lo = float.NegativeInfinity, hi = float.PositiveInfinity;
            for (int k = 0; k < 2; k++)
            {
                float first = -mid[k]/dir[k], last = (size[k]-mid[k])/dir[k];
                lo = Math.Max(lo,Math.Min(first,last));
                hi = Math.Min(hi,Math.Max(first,last));
            }
            float margin = 48*_unit;
            _rifts.Add(new(mid+dir*(lo-margin),mid+dir*(hi+margin),dir,Starts[i],
                i == geometry.Lines.Count-1 ? 1.55f : Range(.8f,1.1f)));
        }
        _axis = _rifts[^1].Axis;
        _normal = new Vector2(-_axis.Y,_axis.X);

        foreach (var polygon in geometry.Pieces)
        {
            var pivot = polygon.Aggregate(Vector2.Zero,(sum,p) => sum+p)/polygon.Length;
            var cuts = new bool[polygon.Length];
            float area = 0;
            for (int i=0; i<polygon.Length; i++)
            {
                var p = polygon[i];
                var q = polygon[(i+1)%polygon.Length];
                var midpoint = (p+q)*.5f;
                cuts[i] = _bounds.Grow(-.01f).HasPoint(midpoint);
                area += Math.Abs((p-pivot).Cross(q-pivot))*.5f;
            }
            float mass = Mathf.Clamp(Mathf.Sqrt(area/(size.X*size.Y))*2.8f,0,1);
            float side = (pivot-hit).Dot(_normal) >= 0 ? 1 : -1;
            // 冲量从命中点扩散，沿终斩法线把两侧分开，越小的碎片越早脱离。
            var radial = (pivot-hit).Normalized();
            var direction = (radial + _normal*(side*.42f) + _axis*.14f).Normalized();
            float delay = .026f*mass + .018f*pivot.DistanceTo(hit)/size.Length();
            float speed = Range(1550,2150)*(1.45f-.77f*mass);
            var path = new FractureFlight(pivot,direction,speed,Range(4.1f,5.6f),Range(1750,2600));
            float life = Range(.49f,.59f)+mass*.10f;
            float spin = side*Range(.7f,2.4f)*(1.25f-.85f*mass);
            float tilt = Range(4,7)*(1.38f-.94f*mass);
            _panels.Add(new(polygon.Select(p=>p-pivot).ToArray(),polygon.Select(p=>p/size).ToArray(),
                cuts,path,delay,spin,tilt,direction.Angle(),life));
        }
        _panels.Sort((x,y) => x.Path.Speed.CompareTo(y.Path.Speed));
        for (int i=0; i<68; i++)
        {
            var direction = _axis.Rotated(Range(-.83f,.83f)) * (i%3==0 ? -1 : 1);
            _embers.Add(new(new(hit,direction,Range(720,3600),Range(6,12),Range(340,940)),
                Range(0,.035f),Range(.17f,.44f),Range(1.2f,4.5f)));
        }
    }

    private static float Clamp(float x) => Mathf.Clamp(x,0,1);
    private static Color Fade(Color c,float opacity) => new(c,Clamp(opacity));
    private static void Glow(CanvasItem canvas,Texture2D glow,Vector2 p,float r,Color tint)
    {
        var v = Vector2.One*r;
        canvas.DrawTextureRect(glow,new Rect2(p-v,2*v),false,tint);
    }

    internal void Draw(CanvasItem canvas, Texture2D frame, Texture2D glow, float time)
    {
        float t = time-HoldStart-Hold;
        if (t<0)
        {
            DrawRifts(canvas,frame,glow,time);
            return;
        }

        // 仅短暂压暗底层。切口露出实时画面，各层滑落时边缘逐渐冷却。
        canvas.DrawRect(_bounds,Fade(_ink,.73f*(1-Mathf.SmoothStep(.025f,.34f,t))));
        foreach (var panel in _panels) DrawPanel(canvas,frame,panel,t);
        canvas.DrawSetTransform(Vector2.Zero);
        float hot = 1-Mathf.SmoothStep(0,.15f,t);
        if (hot>0)
        {
            Glow(canvas,glow,_hit,300*_unit,Fade(_palette.Glow,.7f*hot));
            Glow(canvas,glow,_hit,145*_unit,Fade(_palette.Body,hot));
            Glow(canvas,glow,_hit,70*_unit,Fade(_palette.Edge,hot));
        }
        foreach (var ember in _embers)
        {
            float age = t-ember.Delay;
            if (age<0 || age>=ember.Life) continue;
            float u = age/ember.Life;
            var p = ember.Path.Position(age,_strength,_unit);
            float r = ember.Size*_unit*(1-.65f*u);
            float alpha = 1-u*u;
            if (r>1.8f) Glow(canvas,glow,p,r*4,Fade(_palette.Glow,alpha*.65f));
            var tail = ember.Path.Position(Math.Max(0,age-.018f),_strength,_unit);
            var along = p-tail+ember.Path.Direction*r;
            var across = along.Normalized().Orthogonal()*r*.68f;
            canvas.DrawColoredPolygon([p+along*.25f,p+across,p-along,p-across],
                Fade(_palette.Edge.Lerp(_palette.Body,Mathf.Sqrt(u)),alpha));
        }
        if (_flash && t<.04f)
            canvas.DrawRect(_bounds,Fade(_palette.Edge,.32f*Math.Min(_strength,2)*(1-t/.04f)));
    }

    private void DrawRifts(CanvasItem canvas,Texture2D frame,Texture2D glow,float time)
    {
        // 只移动快照的分片，原始纹理和碎片起点不变。定格前所有位移归零。
        Span<float> pulses = stackalloc float[_rifts.Count];
        float strength = _unit*(.55f+.3f*Math.Min(_strength,3));
        bool moving = false;
        for (int i=0; i<_rifts.Count; i++)
        {
            var rift = _rifts[i];
            float age = time-rift.Time;
            pulses[i] = Mathf.SmoothStep(0,.009f,age)*(1-Mathf.SmoothStep(.021f,.098f,age));
            moving |= pulses[i]>0;
        }
        // 用未位移的底图补齐屏幕边缘。
        canvas.DrawTextureRect(frame,_bounds,false);
        if (moving)
        {
            _tint[0] = Colors.White;
            foreach (var panel in _panels)
            {
                var shift = Vector2.Zero;
                for (int i=0; i<_rifts.Count; i++)
                {
                    if (pulses[i]<=0) continue;
                    var rift = _rifts[i];
                    var n = rift.Axis.Orthogonal();
                    float side = (panel.Path.Origin-rift.Start).Dot(n)>=0 ? 1 : -1;
                    shift += (rift.Axis*17+n*6)*(side*strength*rift.Weight*pulses[i]);
                }
                canvas.DrawSetTransform(panel.Path.Origin+shift);
                canvas.DrawPolygon(panel.Shape,_tint,panel.Uv,frame);
            }
            canvas.DrawSetTransform(Vector2.Zero);
        }

        canvas.DrawRect(_bounds,Fade(_ink,.46f*Mathf.SmoothStep(0,.13f,time)));

        for (int i=0; i<_rifts.Count; i++)
        {
            var rift = _rifts[i];
            if (time<=rift.Time) continue;
            var a = rift.Start;
            var b = rift.End;
            float pulse = pulses[i];
            canvas.DrawLine(a,b,_ink,3*_unit,_aa);
            canvas.DrawLine(a,b,Fade(_palette.Body,.58f),1.35f*_unit,_aa);
            if (pulse<.01f) continue;

            // 双侧亮边包住暗缝，断裂瞬间白亮，随后露出暗色内部。
            float width = strength*rift.Weight;
            var n = rift.Axis.Orthogonal();
            var rim = n*(6*width*pulse);
            canvas.DrawLine(a,b,Fade(_palette.Glow,.24f*pulse),width*35,_aa);
            canvas.DrawLine(a,b,Fade(_palette.Body,.68f*pulse),width*17*pulse,_aa);
            canvas.DrawLine(a,b,_ink,width*12*pulse,_aa);
            canvas.DrawLine(a+rim,b+rim,Fade(_palette.Edge,pulse),3*_unit,_aa);
            canvas.DrawLine(a-rim,b-rim,Fade(_palette.Body,pulse),2*_unit,_aa);
            float flare = 1-Mathf.SmoothStep(.012f,.041f,time-rift.Time);
            canvas.DrawLine(a,b,Fade(_palette.Edge,flare*pulse),width*10,_aa);

            float u = (time-rift.Time)/.098f;
            for (int j=1; j<=24; j++)
            {
                float side = j%2==0 ? 1 : -1;
                var p = a.Lerp(b,(j+(j*17%7)*.11f)/25f)
                    + n*(side*width*(6+(j*31%76)*u*(2-u)));
                float r = width*(2.4f+j*13%6)*(1-u*u);
                if (r<.5f) continue;
                if (j%3==0) Glow(canvas,glow,p,5*r,Fade(_palette.Body,.62f*pulse));
                var x = rift.Axis*r;
                var y = n*(r*.65f);
                canvas.DrawColoredPolygon([p+x,p+y,p-x,p-y],Fade(_palette.Edge.Lerp(_palette.Body,u),pulse));
            }
        }
        float hit = pulses[^1];
        if (hit>0)
        {
            Glow(canvas,glow,_hit,210*strength,Fade(_palette.Glow,.8f*hit));
            Glow(canvas,glow,_hit,88*strength,Fade(_palette.Edge,hit));
        }
    }

    private void DrawPanel(CanvasItem canvas,Texture2D frame,Panel p,float elapsed)
    {
        float t = Math.Max(0,elapsed-p.Delay);
        if (t>=p.Life) return;
        var position = p.Path.Position(t,_strength,_unit);
        float burst = 1-Mathf.Exp(-p.Path.Drag*t);
        float turn = (t+.09f*burst)*Mathf.Sqrt(_strength);
        float facing = Mathf.Cos(p.Tilt*turn);
        float fade = 1-Mathf.SmoothStep(.52f,1,t/p.Life);
        // 围绕各块自身的轴翻面；接近侧立时避免退化的投影。
        if (Math.Abs(facing)<.015f) return;
        var transform = new Transform2D(p.Axis+p.Spin*turn,position)
            * new Transform2D(0,new Vector2(facing,1),0,Vector2.Zero)
            * new Transform2D(-p.Axis,Vector2.Zero);
        canvas.DrawSetTransformMatrix(transform);
        float heat = 1-Mathf.SmoothStep(.016f,.22f,t);
        float glint = (t-.13f-p.Delay*4)/.38f;
        float light = (.55f+.45f*Math.Abs(facing))*(1-.24f*burst);
        _tint[0] = Fade(Colors.White.Lerp(_palette.Body,.18f*(1-heat))*light,fade);
        canvas.DrawPolygon(p.Shape,_tint,p.Uv,frame);
        for (int i=0; i<p.Shape.Length; i++)
        {
            if (!p.Cuts[i]) continue;
            var a = p.Shape[i];
            var b = p.Shape[(i+1)%p.Shape.Length];
            if (heat>.03f)
                canvas.DrawLine(a,b,Fade(_palette.Glow,heat*.36f),_unit*(2+heat*7),_aa);
            canvas.DrawLine(a,b,Fade(_palette.Body,fade*(.36f+heat)),_unit*(1.3f+heat*1.6f),_aa);
            if (heat>.08f)
                canvas.DrawLine(a,b,Fade(_palette.Edge,heat),1.55f*_unit,_aa);
            // 断面翻落时，一束反光沿长边滑出，随碎片一起淡去。
            if (glint>0 && glint<1 && a.DistanceSquaredTo(b)>160*160*_unit*_unit)
            {
                float shine = Mathf.Sin(glint*Mathf.Pi)*fade;
                var mid = a.Lerp(b,glint);
                var along = (b-a).Normalized()*Math.Min(64*_unit*shine,a.DistanceTo(b)*Math.Min(glint,1-glint));
                if (along.LengthSquared()<1) continue;
                var rim = along.Normalized().Orthogonal()*(2.6f*_unit);
                canvas.DrawColoredPolygon([mid-along,mid+rim,mid+along,mid-rim],Fade(_palette.Edge,shine));
            }
        }
    }
}
