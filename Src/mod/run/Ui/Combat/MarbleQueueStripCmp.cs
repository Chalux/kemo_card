using System.Globalization;
using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Global.Ui.Themes;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 图形化弹珠待发队列条：用彩色光泽微球、点数与词条小徽标取代纯文本列表。
/// <see cref="Compact"/> 为缩略面板单行模式（超宽显示 <c>+N</c>）；大盘/预览为自动换行网格并撑开 <see cref="ScrollContainer"/> 滚动高度。
/// </summary>
public partial class MarbleQueueStripCmp : Control
{
    private const float FullCellWidth = 50f;
    private const float FullCellHeight = 30f;
    private const float CellGapX = 4f;
    private const float CellGapY = 4f;
    private const float CompactHeight = 36f;
    private const float CompactItemWidth = 34f;
    private const float DefaultFullWidth = 320f;

    private static readonly Color CardBg = new(0.10f, 0.09f, 0.22f, 0.90f);
    private static readonly Color NextCardBg = new(0.18f, 0.16f, 0.36f, 0.96f);
    private static readonly Color BorderDim = new(0.38f, 0.36f, 0.56f, 0.72f);
    private static readonly Color InkDark = new("11132a");
    private static readonly Color Blast = new("ff9047");
    private static readonly Color Ghost = new("ba8aff");
    private static readonly Color SpawnGreen = new("84e15c");
    private static readonly Color ChainGreen = new("65e8bb");
    private static readonly Color AntiGravityCyan = new("80e8ff");

    private readonly List<QueueEntry> _entries = [];
    private bool _compact = true;
    private float _lastLayoutWidth = -1f;

    private readonly record struct QueueEntry(
        int Points,
        float Radius,
        MarbleColor Color,
        bool Ghost,
        bool IgnoreGravity,
        bool HasBomb,
        bool HasChain,
        bool HasSpawn);

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what == NotificationResized && MathF.Abs(Size.X - _lastLayoutWidth) > 2f)
        {
            UpdateMinimumHeight();
            QueueRedraw();
        }
    }

    public void Bind(MarbleQueue? queue, bool compact)
    {
        var changed = _compact != compact;
        _compact = compact;

        var count = queue?.Count ?? 0;
        if (!changed && count == _entries.Count)
        {
            var same = true;
            for (var i = 0; i < count; i++)
            {
                if (!Matches(queue![i], _entries[i]))
                {
                    same = false;
                    break;
                }
            }
            if (same)
                return;
        }

        _entries.Clear();
        if (queue is not null)
        {
            for (var i = 0; i < queue.Count; i++)
                _entries.Add(Capture(queue[i]));
        }

        UpdateMinimumHeight();
        QueueRedraw();
    }

    private static QueueEntry Capture(MarbleBallSpec spec)
    {
        var hasBomb = false;
        var hasChain = false;
        var hasSpawn = false;
        var effects = spec.Effects;
        for (var i = 0; i < effects.Count; i++)
        {
            if (effects[i].IsExhausted)
                continue;
            switch (effects[i])
            {
                case MarbleBallBombEffect: hasBomb = true; break;
                case MarbleBallChainEffect: hasChain = true; break;
                case MarbleBallFirstHitSpawnEffect: hasSpawn = true; break;
            }
        }
        return new QueueEntry(
            spec.Points,
            spec.Radius,
            spec.Color,
            MarbleBallTraitsRules.Has(spec.Traits, MarbleBallTraits.GhostThroughPegs),
            MarbleBallTraitsRules.Has(spec.Traits, MarbleBallTraits.IgnoreGravity),
            hasBomb,
            hasChain,
            hasSpawn);
    }

    private static bool Matches(MarbleBallSpec spec, QueueEntry entry)
    {
        if (spec.Points != entry.Points ||
            MathF.Abs(spec.Radius - entry.Radius) > 0.01f ||
            spec.Color != entry.Color ||
            MarbleBallTraitsRules.Has(spec.Traits, MarbleBallTraits.GhostThroughPegs) != entry.Ghost ||
            MarbleBallTraitsRules.Has(spec.Traits, MarbleBallTraits.IgnoreGravity) != entry.IgnoreGravity)
        {
            return false;
        }
        var current = Capture(spec);
        return current.HasBomb == entry.HasBomb &&
            current.HasChain == entry.HasChain &&
            current.HasSpawn == entry.HasSpawn;
    }

    private void UpdateMinimumHeight()
    {
        if (_compact)
        {
            _lastLayoutWidth = Size.X;
            CustomMinimumSize = new Vector2(0f, CompactHeight);
            return;
        }

        if (_entries.Count == 0)
        {
            _lastLayoutWidth = Size.X;
            CustomMinimumSize = new Vector2(0f, 34f);
            return;
        }

        // 未完成首帧排版时也按默认参考宽度立即计算最小高度，确保滚动条判定与首帧显示稳定。
        var width = Size.X > 40f ? Size.X : (GetParent() is Control p && p.Size.X > 40f ? p.Size.X - 12f : DefaultFullWidth);
        _lastLayoutWidth = Size.X;
        var cols = Math.Max(1, (int)((width + CellGapX) / (FullCellWidth + CellGapX)));
        var rows = (_entries.Count + cols - 1) / cols;
        var minH = MathF.Max(34f, rows * FullCellHeight + Math.Max(0, rows - 1) * CellGapY + 4f);
        CustomMinimumSize = new Vector2(0f, minH);
    }

    public override void _Draw()
    {
        var font = GetThemeDefaultFont();
        if (font is null)
            return;

        if (_entries.Count == 0)
        {
            var emptyText = Localization.Tr("UI_MARBLE_QUEUE_EMPTY");
            var y = MathF.Max(16f, Size.Y * 0.5f + 4f);
            DrawString(font, new Vector2(4f, y), emptyText, HorizontalAlignment.Left, MathF.Max(60f, Size.X - 8f), 11, KemoPalette.TextDisabled);
            return;
        }

        if (_compact)
            DrawCompactStrip(font);
        else
            DrawFullGrid(font);
    }

    private void DrawCompactStrip(Font font)
    {
        var availW = MathF.Max(60f, Size.X);
        var moreReserve = 30f;
        var maxFitAll = Math.Max(1, (int)((availW + 3f) / (CompactItemWidth + 3f)));
        var showCount = _entries.Count <= maxFitAll
            ? _entries.Count
            : Math.Max(1, (int)((availW - moreReserve + 3f) / (CompactItemWidth + 3f)));
        var overflow = _entries.Count - showCount;

        var x = 1f;
        var cellH = MathF.Min(CompactHeight - 4f, MathF.Max(26f, Size.Y - 4f));
        var y = MathF.Max(0f, (Size.Y - cellH) * 0.5f);

        for (var i = 0; i < showCount; i++)
        {
            var entry = _entries[i];
            var rect = new Rect2(x, y, CompactItemWidth, cellH);
            DrawQueueChip(font, rect, entry, isNext: i == 0, compact: true);
            x += CompactItemWidth + 3f;
        }

        if (overflow > 0)
        {
            var badgeRect = new Rect2(x, y + 3f, MathF.Max(24f, availW - x - 1f), cellH - 6f);
            DrawRect(badgeRect, new Color(0.16f, 0.14f, 0.30f, 0.92f), true);
            DrawRect(badgeRect, BorderDim, false, 1f);
            var text = $"+{overflow}";
            DrawString(font, new Vector2(badgeRect.Position.X, badgeRect.Position.Y + badgeRect.Size.Y * 0.7f),
                text, HorizontalAlignment.Center, badgeRect.Size.X, 10, Colors.White);
        }
    }

    private void DrawFullGrid(Font font)
    {
        var availW = Size.X > 40f ? Size.X : DefaultFullWidth;
        var cols = Math.Max(1, (int)((availW + CellGapX) / (FullCellWidth + CellGapX)));

        for (var i = 0; i < _entries.Count; i++)
        {
            var row = i / cols;
            var col = i % cols;
            var rect = new Rect2(
                col * (FullCellWidth + CellGapX) + 1f,
                row * (FullCellHeight + CellGapY) + 2f,
                FullCellWidth,
                FullCellHeight);
            DrawQueueChip(font, rect, _entries[i], isNext: i == 0, compact: false);
        }
    }

    private void DrawQueueChip(Font font, Rect2 rect, QueueEntry entry, bool isNext, bool compact)
    {
        var tint = entry.Ghost ? Ghost : MarbleBoardCmp.ResolveMarbleColor(entry.Color);
        var border = isNext ? tint.Lightened(0.32f) : BorderDim;

        DrawRect(rect, isNext ? NextCardBg : CardBg, true);
        DrawRect(rect, border, false, isNext ? 1.6f : 1f);

        // 迷你光泽弹珠（半径按球体大小轻微缩放）
        var sizeScale = Math.Clamp(entry.Radius / 9.5f, 0.78f, 1.24f);
        var ballR = (compact ? 6.2f : 7.8f) * sizeScale;
        var ballCenter = new Vector2(
            rect.Position.X + (compact ? 9.5f : 12.5f),
            rect.Position.Y + rect.Size.Y * 0.5f);

        var bodyAlpha = entry.Ghost ? 0.55f : 1f;
        DrawCircle(ballCenter, ballR, new Color(tint.Darkened(0.35f), bodyAlpha), true);
        DrawCircle(ballCenter, ballR * 0.88f, new Color(tint.Lerp(Colors.White, 0.25f), bodyAlpha), true);
        DrawCircle(ballCenter + new Vector2(-ballR * 0.25f, -ballR * 0.28f), ballR * 0.28f, new Color(1f, 1f, 1f, 0.9f * bodyAlpha), true);

        if (entry.IgnoreGravity)
        {
            DrawArc(ballCenter, ballR + 1.5f, -0.55f, 0.55f, 6, AntiGravityCyan, 1.1f, true);
            DrawArc(ballCenter, ballR + 1.5f, MathF.PI - 0.55f, MathF.PI + 0.55f, 6, AntiGravityCyan, 1.1f, true);
        }

        // 点数标签
        var label = entry.Points.ToString(CultureInfo.InvariantCulture);
        var fontSize = compact ? 10 : 12;
        var textX = rect.Position.X + (compact ? 17f : 22f);
        var textW = MathF.Max(10f, rect.End.X - textX - 2f);
        var baselineY = rect.Position.Y + rect.Size.Y * 0.5f + fontSize * 0.36f;
        DrawString(font, new Vector2(textX, baselineY), label, HorizontalAlignment.Center, textW, fontSize,
            isNext ? Colors.White : tint.Lerp(Colors.White, 0.55f));

        // 底部/右上词条微标点
        var dotX = rect.End.X - 4f;
        var dotY = rect.Position.Y + 4f;
        if (entry.HasBomb)
        {
            DrawCircle(new Vector2(dotX, dotY), 2.3f, InkDark, true);
            DrawCircle(new Vector2(dotX, dotY), 1.6f, Blast, true);
            dotX -= 5f;
        }
        if (entry.HasChain)
        {
            DrawCircle(new Vector2(dotX, dotY), 2.3f, InkDark, true);
            DrawCircle(new Vector2(dotX, dotY), 1.6f, ChainGreen, true);
            dotX -= 5f;
        }
        if (entry.HasSpawn)
        {
            DrawCircle(new Vector2(dotX, dotY), 2.3f, InkDark, true);
            DrawCircle(new Vector2(dotX, dotY), 1.6f, SpawnGreen, true);
        }

        // 非缩略模式首个标记微小角标
        if (!compact && isNext)
            DrawLine(new Vector2(rect.Position.X + 2f, rect.End.Y - 1.5f),
                new Vector2(rect.End.X - 2f, rect.End.Y - 1.5f),
                tint.Lightened(0.25f), 1.8f, true);
    }
}
