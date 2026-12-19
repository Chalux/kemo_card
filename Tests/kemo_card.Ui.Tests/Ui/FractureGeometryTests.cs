using Godot;
using KemoCard.Mod.Run.Ui.CombatUi.Presentation;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public class FractureGeometryTests
{
    [TestCase(640,360)]
    [TestCase(920,260)]
    [TestCase(0,719)]
    public void LaunchStaysOnHitRayBeforeGravity(int x, int y)
    {
        var hit = new Vector2(x,y);
        for (int i=0; i<24; i++)
        {
            var ray = Vector2.FromAngle(i*Mathf.Tau/24);
            foreach (float offset in new[] { 0f, 160f })
            {
                var origin = hit + ray*offset;
                var path = new FractureFlight(origin,ray,1850,8,640);
                Assert.That(path.Position(0,1.5f,1),Is.EqualTo(origin));
                float previous = offset;
                for (int frame=1; frame<=6; frame++)
                {
                    var delta = path.Position(frame/60f,1.5f,1)-hit;
                    Assert.That(Math.Abs(delta.Cross(ray)),Is.LessThan(.001f));
                    Assert.That(delta.Dot(ray),Is.GreaterThan(previous));
                    previous = delta.Dot(ray);
                }
            }
        }
    }

    [TestCase(1280,720)]
    [TestCase(2400,1080)]
    [TestCase(720,1280)]
    public void ShardsCoverScreenWithoutDegenerateFaces(int w,int h)
    {
        var size = new Vector2(w,h);
        foreach (var point in new[] { Vector2.Zero, size, size*.5f, new Vector2(w-1,1), new Vector2(0,h*.31f) })
        foreach (bool glass in new[]{true,false})
        for (int seed=0;seed<30;seed++)
        {
            var mesh = new FractureGeometry(size,point,glass,new Random(seed));
            double area = 0;
            foreach (var poly in mesh.Pieces)
            {
                Assert.That(poly.Length,Is.GreaterThanOrEqualTo(3));
                double twiceArea = 0;
                for (int i=2;i<poly.Length;i++)
                    twiceArea += (poly[i-1]-poly[0]).Cross(poly[i]-poly[0]);
                Assert.That(twiceArea,Is.GreaterThan(0));
                area += twiceArea*.5;
            }
            Assert.That(area,Is.EqualTo(w*h).Within(3), $"hit={point} glass={glass} seed={seed}");
            if (glass) Assert.That(mesh.Lines[0].A,Is.EqualTo(point));
            else
            {
                var (a,b)=mesh.Lines[^1];
                Assert.That((a+b)*.5f,Is.EqualTo(point).Using<Vector2>((x,y)=>x.DistanceTo(y)<.001f));
            }
        }
    }
}
