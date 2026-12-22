namespace CodexUsageWidget;

/// <summary>
/// Android 6열 그리드와 같은 순서 기반 흐름 배치 계산. 편집기 캔버스와 테스트가 함께 쓴다.
/// </summary>
internal static class DeckGridLayout
{
    internal const int Columns = 6;

    internal static IReadOnlyList<Rectangle> Arrange(IReadOnlyList<DeckTile> tiles, int cellWidth, int cellHeight, int gap)
    {
        var rects = new Rectangle[tiles.Count];
        var column = 0;
        var row = 0;
        for (var i = 0; i < tiles.Count; i++)
        {
            var span = Math.Clamp(tiles[i].Span, 1, Columns);
            if (column > 0 && column + span > Columns)
            {
                row++;
                column = 0;
            }
            rects[i] = new Rectangle(
                column * (cellWidth + gap),
                row * (cellHeight + gap),
                span * cellWidth + (span - 1) * gap,
                cellHeight);
            column += span;
            if (column >= Columns)
            {
                row++;
                column = 0;
            }
        }
        return rects;
    }

    /// <summary>끌고 있는 타일을 제외한 목록에서 삽입할 위치(0..개수)를 계산한다.</summary>
    internal static int InsertIndex(IReadOnlyList<DeckTile> tiles, IReadOnlyList<Rectangle> rects, Point point, int excludeIndex)
    {
        var index = 0;
        for (var i = 0; i < tiles.Count; i++)
        {
            if (i == excludeIndex) continue;
            var rect = rects[i];
            var before = point.Y > rect.Bottom
                || (point.Y >= rect.Top && point.X > rect.Left + rect.Width / 2);
            if (before) index++;
            else break;
        }
        return index;
    }

    internal static int SpanFromDrag(int tileLeft, int x, int cellWidth, int gap, int minimumSpan)
    {
        var span = (int)Math.Round((x - tileLeft) / (double)(cellWidth + gap), MidpointRounding.AwayFromZero);
        return Math.Clamp(span, minimumSpan, Columns);
    }

    internal static int MinimumSpan(DeckTile tile) => tile.Kind is "media" or "volume" ? 2 : 1;
}
