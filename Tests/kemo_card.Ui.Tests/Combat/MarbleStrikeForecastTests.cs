using KemoCard.Mod.Combat.Marble;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class MarbleStrikeForecastTests
{
    private static MarbleBoard CreateBoard(MarblePhysicsConfig config, params MarblePegDefinition[] pegs) =>
        new(config, pegs);

    private static MarbleBall SpawnBall(MarbleBoard board, MarbleVec position, MarbleVec velocity, MarbleBallSpec? spec = null)
    {
        Assert.That(board.TrySpawnActive(spec ?? new MarbleBallSpec(1, 8f), position, velocity), Is.True);
        return board.ActiveBalls[^1];
    }

    private static MarblePhysicsConfig Config(int cpThreshold, int scpThreshold) =>
        MarblePhysicsConfig.Default with
        {
            DefaultCpThreshold = cpThreshold,
            DefaultScpThreshold = scpThreshold,
            PegRadiusGrowthOnHit = 0f,
        };

    private static MarblePegDefinition Peg(string id, float x, float y, MarblePegEffect? effect = null) =>
        new(id, new MarbleVec(x, y), 12f, 1, effect, MarbleColor.Red);

    [Test]
    public void Forecast_reports_ccount_when_next_strike_reaches_cp_threshold()
    {
        var board = CreateBoard(Config(cpThreshold: 1, scpThreshold: 999), Peg("p0", 260f, 300f));
        var ball = SpawnBall(board, new MarbleVec(260f, 200f), new MarbleVec(0f, 300f));

        Assert.That(board.TryForecastNextStrike(ball, 60, out var forecast), Is.True);
        Assert.That(forecast.TriggersCCount, Is.True, "CP 阈值 1 时下一次碰撞必然加 C-Count");
        Assert.That(forecast.TriggersBomb, Is.False);
        Assert.That(forecast.BombSize, Is.Null);
        Assert.That(forecast.BombCenter, Is.Null);
        Assert.That(forecast.StepsUntilStrike, Is.GreaterThan(0));
    }

    [Test]
    public void Forecast_reports_bomb_tier_when_next_strike_reaches_scp_threshold()
    {
        var board = CreateBoard(Config(cpThreshold: 999, scpThreshold: 1), Peg("p0", 260f, 300f));
        var ball = SpawnBall(board, new MarbleVec(260f, 200f), new MarbleVec(0f, 300f));

        Assert.That(board.TryForecastNextStrike(ball, 60, out var forecast), Is.True);
        Assert.That(forecast.TriggersBomb, Is.True, "SCP 阈值 1 时下一次碰撞必然爆弹");
        Assert.That(forecast.BombSize, Is.EqualTo(EMarbleBombSize.Small));
        Assert.That(forecast.TriggersCCount, Is.False);
    }

    [Test]
    public void Forecast_reports_peg_attached_bomb()
    {
        var effect = new MarblePegEffect("fx-bomb", Kind: EMarblePegEffectKind.Bomb, BombSize: EMarbleBombSize.Large);
        var board = CreateBoard(Config(cpThreshold: 999, scpThreshold: 999), Peg("p0", 260f, 300f, effect));
        var ball = SpawnBall(board, new MarbleVec(260f, 200f), new MarbleVec(0f, 300f));

        Assert.That(board.TryForecastNextStrike(ball, 60, out var forecast), Is.True);
        Assert.That(forecast.TriggersBomb, Is.True);
        Assert.That(forecast.BombSize, Is.EqualTo(EMarbleBombSize.Large));
        Assert.That(forecast.BombCenter, Is.EqualTo(new MarbleVec(260f, 300f)));
        Assert.That(forecast.TriggersCCount, Is.False);
    }

    [Test]
    public void Forecast_reports_ball_own_bomb_on_hit()
    {
        var board = CreateBoard(Config(cpThreshold: 999, scpThreshold: 999), Peg("p0", 260f, 300f));
        var spec = new MarbleBallSpec(1, 8f, MarbleColor.Red, effects: [new MarbleBallBombEffect(EMarbleBombSize.Normal)]);
        var ball = SpawnBall(board, new MarbleVec(260f, 200f), new MarbleVec(0f, 300f), spec);

        Assert.That(board.TryForecastNextStrike(ball, 60, out var forecast), Is.True);
        Assert.That(forecast.TriggersBomb, Is.True);
        Assert.That(forecast.BombSize, Is.EqualTo(EMarbleBombSize.Normal));
        Assert.That(forecast.BombCenter!.Value.Y, Is.LessThan(300f));
    }

    [Test]
    public void Forecast_has_no_warning_when_thresholds_are_far_away()
    {
        var board = CreateBoard(Config(cpThreshold: 6, scpThreshold: 8), Peg("p0", 260f, 300f));
        var ball = SpawnBall(board, new MarbleVec(260f, 200f), new MarbleVec(0f, 300f));

        Assert.That(board.TryForecastNextStrike(ball, 60, out var forecast), Is.True);
        Assert.That(forecast.HasWarning, Is.False, "新球离 CP / SCP 阈值还远，不该有预警");
    }

    [Test]
    public void Forecast_returns_false_when_ball_leaves_before_striking()
    {
        var board = CreateBoard(Config(cpThreshold: 1, scpThreshold: 1), Peg("p0", 100f, 100f));
        var ball = SpawnBall(board, new MarbleVec(260f, 600f), new MarbleVec(0f, 600f));

        Assert.That(board.TryForecastNextStrike(ball, 60, out _), Is.False, "球先离盘就没有下一次碰撞");
    }

    [Test]
    public void Forecast_returns_false_for_ball_not_on_board()
    {
        var board = CreateBoard(Config(cpThreshold: 1, scpThreshold: 1), Peg("p0", 260f, 300f));
        var ball = SpawnBall(board, new MarbleVec(260f, 200f), new MarbleVec(0f, 300f));
        board.ResetRound();

        Assert.That(board.TryForecastNextStrike(ball, 60, out _), Is.False, "已离场的球没有下一次碰撞");
    }

    [Test]
    public void Forecast_does_not_change_board_or_ball_state()
    {
        var config = Config(cpThreshold: 1, scpThreshold: 1);
        var pegs = new[] { Peg("p0", 260f, 300f) };
        var forecastBoard = CreateBoard(config, pegs);
        var plainBoard = CreateBoard(config, pegs);
        var forecastBall = SpawnBall(forecastBoard, new MarbleVec(260f, 200f), new MarbleVec(0f, 300f));
        var plainBall = SpawnBall(plainBoard, new MarbleVec(260f, 200f), new MarbleVec(0f, 300f));

        Assert.That(forecastBoard.TryForecastNextStrike(forecastBall, 60, out _), Is.True);
        Assert.That(forecastBall.ContactedPegIds, Is.Empty, "预测不得把撞钉记进本体的接触集合");
        Assert.That(forecastBall.Position, Is.EqualTo(new MarbleVec(260f, 200f)));

        for (var i = 0; i < 40; i++)
        {
            forecastBoard.Step();
            plainBoard.Step();
        }

        Assert.That(forecastBall.Position, Is.EqualTo(plainBall.Position), "预测不得影响实弹轨迹");
        Assert.That(forecastBoard.Count, Is.EqualTo(plainBoard.Count));
        Assert.That(forecastBoard.CCount, Is.EqualTo(plainBoard.CCount));
    }
}
