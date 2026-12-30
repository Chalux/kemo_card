using Godot;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

internal sealed partial class ArcaneImpact
{
    private float UpSign => _effect!=AttackVfx.SolarPillar && _hit.Y<_size.Y*.32f ? 1 : -1;
    private void EruptionPlane() => Local(0,-UpSign);

    private ShaderMaterial? _elementShader;
    private Vector2 _source;

    private void PrepareMeteor()
    {
        float side = _hit.X<_size.X*.5f ? 1 : -1;
        float height = (UpSign>0 ? _size.Y-_hit.Y : _hit.Y)/_scale;
        _source = new Vector2(side*.86f,1)*(height+62);
        PrepareShader("Meteor").SetShaderParameter("incoming",_source);
    }

    private ShaderMaterial PrepareShader(string name)
    {
        var material = new ShaderMaterial
        {
            Shader = GD.Load<Shader>($"res://Src/mod/run/Ui/Combat/Presentation/{name}.gdshader")
        };
        material.SetShaderParameter("target",_hit/_size);
        material.SetShaderParameter("extent",_size*new Vector2(1,UpSign)/_scale);
        material.SetShaderParameter("variation",_motes[0].Phase*32);
        material.SetShaderParameter("age",-_contact);
        material.SetShaderParameter("edge",_edge);
        material.SetShaderParameter("body",_body);
        material.SetShaderParameter("rim",_rim);
        material.SetShaderParameter("pixel_step",_steppedPalette ? 1f : 0f);
        _canvas.AddChild(new ColorRect { Material = material, Size = _size,
            MouseFilter = Control.MouseFilterEnum.Ignore, Name = name+"Layer" });
        _elementShader = material;
        return material;
    }

    private void Meteor(float t,float age)
    {
        EruptionPlane();
        var source = new Vector2(_source.X,-_source.Y);
        if (age<0)
        {
            var head = source*(1-t*t/(_contact*_contact));
            Bloom(head,218,_rim,.92f);
            Bloom(head,142,_body,.75f);
            var normal = source.Normalized().Orthogonal();
            foreach (var m in _motes)
            {
                float u = (m.Phase+t*2.6f)%1;
                var p = head+source.Normalized()*(u*m.Radius*1.55f)
                    +normal*(Mathf.Cos(m.Angle)*(76+u*92));
                var streak = source.Normalized()*(m.Size*14);
                _canvas.DrawLine(p,p+streak,Alpha(_body,(1-u)*.87f),m.Size*.64f,Aa);
            }
            return;
        }

        float shock = 1-Mathf.Exp(-19*age);
        Local(0,.25f);
        Bloom(Vector2.Zero,155+446*shock,_rim,Fade(.12f,.54f,age));
        for (int i=0; i<8; i++)
        {
            float r = (510+_motes[i].Radius*.32f)*shock;
            Ring(r,18,_rim,Fade(0,.29f,age),i*.785f,.61f);
            Ring(r,5,_edge,Fade(.03f,.19f,age),i*.785f,.59f);
        }
        EruptionPlane();
        float impact = Pulse(age,.11f);
        if (impact>.015f)
        {
            for (int i=0; i<20; i++)
            {
                var m = _motes[i];
                var dir = Dir(-Mathf.Pi*(i+.1f+m.Phase*.8f)/20);
                var n = dir.Orthogonal()*(14+5*m.Size);
                var spike = dir*((84+m.Radius*.69f)*(.6f+shock));
                _canvas.DrawPolygon([n,spike,-n],[Alpha(_edge,impact),Alpha(_body,.33f*impact),Alpha(_rim,impact)]);
            }
        }
        Bloom(Vector2.Up*105,445,_rim,Pulse(age,.42f));
        Bloom(Vector2.Up*90,360,_body,Pulse(age,.22f));
        foreach (var m in _motes)
        {
            float life = .41f+m.Phase*.45f;
            if (age>=life) continue;
            float fade = Fade(.19f,life,age);
            var velocity = new Vector2(Mathf.Cos(m.Angle)*1.64f,-.26f-Math.Abs(Mathf.Sin(m.Angle)))*m.Radius;
            Vector2 Position(float a) => velocity*(1-Mathf.Exp(-9*a))+Vector2.Down*(1100*a*a);
            var p = Position(age);
            var trail = Position(Math.Max(0,age-.062f))-p;
            if (trail.LengthSquared()>1)
            {
                var n = trail.Normalized().Orthogonal()*m.Size*1.8f;
                _canvas.DrawPolygon([p-n,p+trail,p+n],[Alpha(_body,fade),Alpha(_rim,0),Alpha(_rim,fade)]);
            }
            Bloom(p,m.Size*9,_body,fade);
            var d = Dir(m.Angle+9*age)*m.Size*1.75f;
            var side = d.Orthogonal()*.66f;
            _canvas.DrawColoredPolygon([p+d,p+side,p-d,p-side],Alpha(_edge,fade));
            _canvas.DrawColoredPolygon([p+d,p+side,p-d],Alpha(_rim.Lerp(Void,.7f),fade));
        }
    }
}
