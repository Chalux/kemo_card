using Godot;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>大块从自己的质心起飞，细屑从命中点起飞。冲量阶段只沿射线运动。</summary>
internal readonly record struct FractureFlight(Vector2 Origin, Vector2 Direction, float Speed, float Drag, float Gravity)
{
    internal Vector2 Position(float age, float strength, float unit)
    {
        float distance = Speed * (1 - Mathf.Exp(-Drag * age)) / Drag;
        float fall = Math.Max(0, age - .105f);
        return Origin + (Direction * (distance * strength) + Vector2.Down * (Gravity * fall * fall)) * unit;
    }
}

/// <summary>顶点使用视口坐标，同时作为快照的采样位置。只使用独立的演出随机源。</summary>
internal sealed class FractureGeometry
{
    internal readonly List<Vector2[]> Pieces = [];
    internal readonly List<(Vector2 A, Vector2 B)> Lines = [];
    private readonly Random _rng;
    private readonly Vector2 _size;
    private readonly Vector2 _hit;
    private float Range(float low, float high) => Mathf.Lerp(low, high, _rng.NextSingle());

    internal FractureGeometry(Vector2 size, Vector2 hit, bool glass, Random rng)
    {
        _rng = rng;
        _size = size;
        _hit = hit;
        if (glass) Glass();
        else Slash();
    }

    private void Slash()
    {
        Pieces.Add([Vector2.Zero, new(_size.X, 0), _size, new(0, _size.Y)]);
        // 三道同向快斩，接反手斜切和贯穿命中点的终斩。靠近角落时镜像整组刀路。
        float[] angles = [-1.10f, -.62f, -1.34f, .88f, .29f];
        float[] offsets = [-.31f, .21f, -.04f, .13f, 0];
        var center = _size*.5f;
        var delta = _hit-center;
        float mirror = delta.X*delta.Y < 0 ? -1 : 1;
        for (int i = 0; i < angles.Length; i++)
        {
            var dir = Vector2.FromAngle((angles[i]+Range(-.055f,.055f))*mirror) * (i==3 ? -1 : 1);
            var normal = dir.Orthogonal();
            var p = i==angles.Length-1 ? _hit
                : center.Lerp(_hit,.35f) + normal * offsets[i] * mirror * Math.Min(_size.Y,_size.X*.65f);
            var reach = dir * _size.Length();
            Lines.Add((p - reach, p + reach));
            for (int j = Pieces.Count - 1; j >= 0; j--)
            {
                var poly = Pieces[j];
                var a = Clip(poly, p, normal);
                var b = Clip(poly, p, -normal);
                if (!Valid(a) || !Valid(b)) continue;
                Pieces[j] = a;
                Pieces.Add(b);
            }
        }
    }

    private void Glass()
    {
        // 同一扇区共享射线和环边，内密外疏。对屏幕边缘裁剪，不移动命中点。
        const int spokes = 17;
        var dirs = new Vector2[spokes];
        var previous = new Vector2[spokes];
        for (int i = 0; i < spokes; i++)
        {
            dirs[i] = Vector2.FromAngle((i + Range(-.31f, .31f)) * Mathf.Tau / spokes);
            previous[i] = _hit;
        }
        foreach (float radius in new[] { .045f, .14f, .34f, .69f, 1.35f, 2.8f })
        {
            var ring = new Vector2[spokes];
            for (int i = 0; i < spokes; i++)
            {
                float distance = radius > 2 ? _size.Length() * 1.9f : radius * _size.Y * Range(.77f, 1.22f);
                ring[i] = _hit + dirs[i] * distance;
            }

            for (int i = 0; i < spokes; i++)
            {
                int j = (i + 1) % spokes;
                var a = previous[i];
                var b = ring[i];
                var c = ring[j];
                var d = previous[j];
                Lines.Add((a, b));
                if (radius < 2 && _rng.NextSingle() < .77f) Lines.Add((b,c));
                if (a == d) AddClipped([a,b,c]);
                else if ((i & 1) == 0)
                {
                    AddClipped([a,b,c]);
                    AddClipped([a,c,d]);
                    if (radius < .35f) Lines.Add((a,c));
                }
                else
                {
                    AddClipped([a,b,d]);
                    AddClipped([d,b,c]);
                }
            }
            previous = ring;
        }
    }

    private void AddClipped(Vector2[] poly)
    {
        poly = Clip(poly, Vector2.Zero, Vector2.Right);
        poly = Clip(poly, Vector2.Zero, Vector2.Down);
        poly = Clip(poly, _size, Vector2.Left);
        poly = Clip(poly, _size, Vector2.Up);
        if (Valid(poly)) Pieces.Add(poly);
    }

    private static bool Valid(Vector2[] poly)
    {
        float area = 0;
        for (int i = 2; i < poly.Length; i++)
            area += (poly[i-1] - poly[0]).Cross(poly[i] - poly[0]);
        return Math.Abs(area) > .1f;
    }

    // 凸多边形与半平面求交。去重以免命中点在窗口边缘时出现零长度边。
    private static Vector2[] Clip(Vector2[] poly, Vector2 p, Vector2 normal)
    {
        if (poly.Length == 0) return poly;
        var output = new List<Vector2>(poly.Length + 1);
        void Add(Vector2 v)
        {
            if (output.Count == 0 || output[^1].DistanceSquaredTo(v) > .0001f) output.Add(v);
        }
        var a = poly[^1];
        float da = (a - p).Dot(normal);
        foreach (var b in poly)
        {
            float db = (b - p).Dot(normal);
            if ((da < 0) != (db < 0)) Add(a.Lerp(b, da / (da - db)));
            if (db >= 0) Add(b);
            a = b;
            da = db;
        }
        if (output.Count > 1 && output[0].DistanceSquaredTo(output[^1]) < .0001f)
            output.RemoveAt(output.Count - 1);
        return output.ToArray();
    }
}
