namespace KemoCard.Mod.Combat.Marble;

public sealed partial class MarbleBoard
{
    #region 下一次碰撞预测（界面提示用，无结算副作用）

    private readonly MarbleAdvanceResult _forecastScratch = new();
    private readonly List<string> _forecastDetachScratch = [];

    /// <summary>
    /// 预测 <paramref name="ball"/> 的下一次撞钉碰撞是否会触发 C-Count 或爆弹。
    /// 在副本球上跑与实弹同一套 <see cref="MarblePhysics.Advance"/>，遇到第一枚新接触的撞钉即停；
    /// <paramref name="maxSteps"/> 步内没有撞钉、或球在此之前离盘时返回 false。
    /// </summary>
    public bool TryForecastNextStrike(MarbleBall ball, int maxSteps, out MarbleStrikeForecast forecast)
    {
        forecast = default;
        ArgumentNullException.ThrowIfNull(ball);
        if (maxSteps <= 0 || !_balls.Contains(ball))
            return false;

        var probe = ball.Body.CloneForForecast();
        for (var step = 1; step <= maxSteps; step++)
        {
            var advance = MarblePhysics.Advance(
                Config,
                _pegs,
                probe,
                MarblePhysicsConfig.FixedDelta,
                scoreContacts: true,
                collectPath: false,
                scratch: _forecastScratch,
                detachScratch: _forecastDetachScratch,
                environment: Environment);

            if (advance.PegContacts.Count > 0)
            {
                forecast = BuildStrikeForecast(ball, advance.PegContacts[0], step);
                return true;
            }

            if (advance.LeftBoard || advance.Expired)
                return false;
        }

        return false;
    }

    /// <summary>与 <c>HandleBallPhysicalStrike</c> 同口径：本次碰撞先把 CP / SCP 计数各 +1 再比对阈值。</summary>
    private MarbleStrikeForecast BuildStrikeForecast(MarbleBall ball, MarblePegContact contact, int stepsUntilStrike)
    {
        var strikes = ball.Strikes;
        var triggersCCount = strikes.WillTriggerCpOnNextStrike(EffectiveCpThreshold);
        var bombSize = strikes.PredictScpBombOnNextStrike(EffectiveScpThreshold)
            ?? ball.ForecastEffectBombOnNextStrike();
        var center = bombSize.HasValue ? contact.Position : contact.Peg.Position;
        bombSize ??= contact.Peg.AttachedEffect is { Kind: EMarblePegEffectKind.Bomb, BombSize: { } pegBomb }
            ? pegBomb
            : null;

        return new MarbleStrikeForecast(triggersCCount, bombSize is not null, bombSize, stepsUntilStrike)
        {
            BombCenter = bombSize.HasValue ? center : null,
        };
    }

    #endregion
}
