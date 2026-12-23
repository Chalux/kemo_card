using Godot;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

internal sealed partial class ArcaneImpact
{
    // 命中后锁住同一张爆发姿态约三帧，尾段追上原时间轴，倒放时也不累积时间。
    private static float StrikeAge(float age)
    {
        if (age<0) return age;
        return Math.Max(.018f,age-.034f*Fade(.12f,.35f,age));
    }

    // 二、三击共用一段下落动作，交接点在上一击熄灭、下一击入画之前。
    private static readonly (float Hit,float Power) SecondWave = (.21f,.80f), FinalWave = (.46f,1.12f);

    private static (float Age,float Power) SolarWave(float pose)
    {
        var wave = pose<.34f ? SecondWave : FinalWave;
        return (pose-wave.Hit,wave.Power);
    }

    private void StrikeRecoil(Texture2D frame,float age)
    {
        bool pillar = _effect == AttackVfx.SolarPillar;
        float strength = 1;
        if (_effect == AttackVfx.ChainRupture)
        {
            if (_flash) age -= ChainImpactTime;
            strength = 1.48f;
        }
        if (pillar && age>=.21f)
        {
            (age,strength) = SolarWave(StrikeAge(age));
            strength *= .45f;
        }
        if (age<0 || age>=.21f) return;
        var axis = _effect switch
        {
            AttackVfx.SolarPillar => new Vector2(0,-UpSign),
            AttackVfx.IceTornado => new Vector2(-.25f,-1),
            AttackVfx.ChainRupture => new Vector2(.32f,.95f),
            AttackVfx.ButterflyRequiem => Vector2.Up*.65f,
            _ => new Vector2(.98f,-.2f)
        };
        float power = Fade(.012f,strength<1 ? .125f : .21f,age);
        if (power<=0) return;
        float kick = Mathf.Cos(77*age)*Mathf.Exp(-14*age)*strength;
        var offset = axis*((pillar ? 33 : 41)*_scale*kick);
        float zoom = (pillar ? .145f : .12f)*power*strength;
        var margin = _size*zoom;
        var origin = (offset-_hit*zoom).Clamp(-margin,Vector2.Zero);
        _canvas.DrawTextureRect(frame,new Rect2(origin,_size+margin),false,Alpha(Colors.White,power));
    }

    // 以受力方向为轴拉开亮芯和暗边，前端冲出后尾端迅速追上。
    private void ImpactRays(float age,bool pillar)
    {
        if (age<0 || age>=.17f) return;
        float alpha = Fade(.03f,.17f,age);
        if (alpha<.015f) return;
        float reach = 1-Mathf.Exp(-58*age);
        float trail = 1-alpha;
        for (int i=0;i<18;i++)
        {
            var m = _motes[i];
            float side = i%2==0 ? 1 : -1;
            float angle = pillar ? .06f+(i/2)*.142f : (m.Phase-.5f)*1.25f;
            var d = new Vector2(side*Mathf.Cos(angle),-Mathf.Sin(angle));
            var n = d.Orthogonal()*(m.Size*6*alpha);
            var origin = new Vector2(side*(pillar ? 34 : 228),0);
            var ray = d*((pillar ? 184 : 130)+m.Radius*.67f)*reach;
            var start = origin+ray*trail;
            var mid = start.Lerp(origin+ray,.27f);
            _canvas.DrawColoredPolygon([start,mid+n,origin+ray,mid-n],Alpha(i%3==0 ? Void : _rim,alpha));
            _canvas.DrawColoredPolygon([start,mid+n*.43f,origin+ray,mid-n*.43f],Alpha(i%3==0 ? _body : _edge,alpha));
        }
        if (_flash && age<.085f)
        {
            var x = Vector2.Right*(780*reach);
            var y = Vector2.Up*(44*alpha);
            _canvas.DrawColoredPolygon([x,y,-x,-y],Alpha(_edge,Fade(.018f,.085f,age)));
        }
    }

    // 追击触地瞬间，光弧压成扁环，火花从两翼向外溅射。
    private void SolarAftershock(float age,float power)
    {
        if (age<0 || age>=.22f) return;
        float spread = 1-Mathf.Exp(-24*age);
        float radius = power*(85+438*spread);
        float alpha = Fade(.025f,.205f,age);
        Local(0,.19f);
        Bloom(Vector2.Zero,radius*1.35f,_body,alpha);
        Ring(radius,38*alpha+2,_rim,alpha);
        Ring(radius,13*alpha+1,_edge,alpha);
        EruptionPlane();
        for (int i=0; i<20; i++)
        {
            var m = _motes[i];
            float life = .12f+.10f*m.Phase;
            if (age>=life) continue;
            float side = i%2==0 ? 1 : -1;
            var dir = new Vector2(side,.16f-.86f*m.Phase);
            var tip = dir*(power*(65+spread*(145+.65f*m.Radius)));
            tip.Y += 960*age*age;
            var tail = tip-dir*(m.Size*26*Fade(0,life,age));
            _canvas.DrawLine(tail,tip,Alpha(_body,Fade(.04f,life,age)),m.Size*1.5f,true);
            _canvas.DrawCircle(tip,m.Size,Alpha(_edge,Fade(.05f,life,age)));
        }
    }

    private void SolarPillar(float t,float age)
    {
        var wave = SolarWave(age);
        _elementShader!.SetShaderParameter("surge",new Vector2(wave.Age,wave.Power));
        float lockOn = Mathf.SmoothStep(0,.13f,t);
        float hit = Pulse(age,.17f);
        float tail = Fade(.12f,.55f,age);
        Local(0,.23f);
        Bloom(Vector2.Zero,150+300*hit,_body,lockOn*tail);
        if (age>=0)
        {
            // 冲击沿地面向外跑，亮边先碎开，光柱随后收束。
            float travel = 1-Mathf.Exp(-25*age);
            for (int i=0; i<12; i++)
            {
                float angle = Mathf.Tau*i/12;
                float radius = 25+(442+_motes[i].Radius*.33f)*travel;
                Ring(radius,18+33*hit,_rim,Fade(.03f,.29f,age),angle,.51f);
                Ring(radius,6+7*hit,_edge,Fade(.03f,.25f,age),angle,.5f);
            }
        }
        SolarAftershock(age-SecondWave.Hit,SecondWave.Power);
        SolarAftershock(age-FinalWave.Hit,FinalWave.Power);
        EruptionPlane();
        ImpactRays(age,true);
        Bloom(Vector2.Up*128,410,_rim,(hit+.33f)*lockOn*tail);
        Bloom(Vector2.Zero,220,_body,lockOn*tail);
        if (age<0)
        {
            float radius = 246*Fade(-.27f,0,age)+14;
            Star(Vector2.Zero,1+72*lockOn,_edge);
            for (int i=0; i<4; i++)
            {
                var d = Dir(i*Mathf.Pi*.5f+.55f*age);
                var p = d*radius;
                var side = d.Orthogonal()*11;
                _canvas.DrawColoredPolygon([p,p+d*35+side,p+d*65,p+d*35-side],Alpha(_body,lockOn));
                _canvas.DrawLine(p,p+d*44,Alpha(_edge,lockOn),3,true);
            }
        }
        for (int i=0; i<_motes.Length; i++)
        {
            var m = _motes[i];
            float side = i%2==0 ? 1 : -1;
            if (age<0)
            {
                float u = (m.Phase+t*2.4f)%1;
                var at = new Vector2(side*(12+m.Radius*.34f*(1-u)), -u*530);
                _canvas.DrawLine(at,at+Vector2.Down*m.Size*7,Alpha(_body,Mathf.Sin(u*Mathf.Pi)*lockOn),2,true);
                continue;
            }
            float a = age-m.Phase*.014f;
            float life = .36f+.41f*m.Phase;
            if (a<=0 || a>=life) continue;
            float alpha = Fade(life*.39f,life,a);
            // 热流中升起的火星与沿抛物线坠落的大块碎石分层运动。
            bool rock = i%4==0;
            float speed = (1-Mathf.Exp(-12*a))*m.Radius;
            var p = new Vector2(side*speed*(.76f+1.03f*m.Phase),
                -speed*(.42f+Math.Abs(Mathf.Sin(m.Angle)))+a*a*(rock ? 1420 : 490));
            if (rock)
            {
                var x = Dir(m.Angle+a*12)*(m.Size*6.5f);
                var y = x.Orthogonal()*.58f;
                _canvas.DrawPolygon([p-x,p+y,p+x,p-y],[Alpha(_edge,alpha),Alpha(_rim,alpha),Alpha(Void,alpha),Alpha(Void,alpha)]);
            }
            else
            {
                Bloom(p,m.Size*7,_body,alpha*.85f);
                var v = new Vector2(side*1.3f,-1.7f+2.1f*a)*(m.Size*9*Fade(0,.24f,a));
                if (v.LengthSquared()>1) _canvas.DrawLine(p,p-v,Alpha(_body,alpha),m.Size*.82f,true);
                if (i%3==0) Star(p,m.Size*2.4f,Alpha(_edge,alpha));
                else _canvas.DrawCircle(p,m.Size*.69f,Alpha(_edge,alpha));
            }
        }
    }

    // 火星从中间的牙尖向外依次脱落，卷曲上浮，尾迹随余烬一起收细。
    private void FangEmbers(float age)
    {
        for (int i=0; i<40; i++)
        {
            var m = _motes[i];
            float x = Mathf.Cos(m.Angle)*260;
            float start = .12f+Math.Abs(x)*.00046f+.065f*m.Phase;
            float u = (age-start)/(.22f+.13f*m.Phase);
            if (u<=0 || u>=1) continue;
            float jaw = i%2==0 ? 1 : -1;
            var root = new Vector2(x-62*jaw,jaw*(54+.18f*m.Radius));
            float phase = m.Angle+u*5;
            float width = m.Size*(1-u)*1.8f;
            float alpha = Mathf.SmoothStep(0,.15f,u)*Fade(.38f,1,u);
            var p = root+new Vector2(49*(Mathf.Sin(phase)-Mathf.Sin(m.Angle)), -u*(98+.34f*m.Radius));
            var v = new Vector2(Mathf.Cos(phase),-.85f)*(width*4);
            Bloom(p,width*7,_body,alpha*.55f);
            _canvas.DrawLine(p-v,p,Alpha(_body,alpha),width,true);
            _canvas.DrawCircle(p,width*.68f,Alpha(_edge,alpha));
        }
    }

    private void PhantomFang(float t,float age)
    {
        float appear = Mathf.SmoothStep(.015f,.18f,t);
        float close = Mathf.Clamp(1+age/.052f,0,1);
        close *= close;
        float tear = Mathf.SmoothStep(.035f,.17f,age);
        float angle = .09f-.27f*close+.22f*tear;
        _elementShader!.SetShaderParameter("bite_pose",new Vector3(close,tear,angle));
        float mist = appear*Fade(.045f,.42f,age);
        Local(angle);
        Bloom(Vector2.Zero,420,Void,mist);
        for (int side=-1; side<=1; side+=2)
        {
            var p = Vector2.Down*(side*(152-110*close));
            Bloom(p,273,_rim,.57f*mist);
        }
        if (age<0)
        {
            // 蓄势时只在眼部和颌骨附近游动，留出噬咬的负形。
            for (int i=0; i<32; i++)
            {
                var m = _motes[i];
                float k = (m.Phase+t*1.55f)%1;
                float side = i%2==0 ? 1 : -1;
                var p = new Vector2(Mathf.Cos(m.Angle)*(196+111*k),side*(128+145*k-85*close));
                var v = new Vector2(Mathf.Sin(t*18+i)*11,side*m.Size*4);
                _canvas.DrawLine(p,p-v,Alpha(_body,mist*Mathf.Sin(k*Mathf.Pi)),2,true);
            }
            return;
        }
        Local(angle,.20f);
        Bloom(Vector2.Zero,740,_edge,Pulse(age,.14f));
        Local(angle);
        ImpactRays(age,false);
        if (age>.12f) FangEmbers(age);
        foreach (var m in _motes)
        {
            float life = .22f+m.Phase*.17f;
            if (age>=life) continue;
            float fade = Fade(life*.34f,life,age);
            float travel = 1-Mathf.Exp(-19*age);
            float dx = Mathf.Cos(m.Angle);
            var p = new Vector2(Math.Sign(dx)*(160+Math.Abs(dx)*(105+m.Radius*1.35f*travel)),
                Mathf.Sin(m.Angle)*m.Radius*.62f*travel-370*age*age);
            p.X += 38*Mathf.Sin(12*age+m.Angle)*age;
            var v = new Vector2(dx*62*(1-travel)+Mathf.Sin(m.Angle+17*age)*4,10*age+2);
            Bloom(p,8*m.Size,_rim,fade);
            _canvas.DrawLine(p,p-v*m.Size,Alpha(_body,fade),m.Size,true);
            _canvas.DrawCircle(p,.72f*m.Size,Alpha(_edge,fade));
        }
    }
}
