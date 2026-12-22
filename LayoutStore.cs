using System.Text;

namespace CodexUsageWidget;

/// <summary>태블릿이 보낸 마지막 프로필별 배치. PC 편집기는 이 값을 시작점으로 쓴다.</summary>
internal sealed class LayoutStore
{
    private readonly object gate = new();
    private readonly FlowDeckStore store;

    internal LayoutStore(FlowDeckStore store) => this.store = store;

    private string PathFor(int profile) => Path.Combine(store.DirectoryPath, $"layout-{profile}.json");

    internal IReadOnlyList<DeckTile>? Load(int profile)
    {
        if (profile < 0 || profile >= DeckProtocol.ProfileNames.Length) return null;
        lock (gate)
        {
            try
            {
                var path = PathFor(profile);
                if (!File.Exists(path)) return null;
                if (!DeckProtocol.TryParse(File.ReadAllText(path, Encoding.UTF8), out var message, out _)
                    || message.Kind != ClientMessageKind.Layout || message.Profile != profile) return null;
                return message.Tiles;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    internal bool SaveFromTablet(int profile, IReadOnlyList<DeckTile> tiles)
    {
        if (profile < 0 || profile >= DeckProtocol.ProfileNames.Length || tiles.Count > DeckProtocol.MaxTiles)
            return false;
        foreach (var tile in tiles)
            if (!DeckProtocol.TryValidateTile(tile, out _)) return false;

        lock (gate)
        {
            try
            {
                var existing = Load(profile);
                if (existing is not null && existing.SequenceEqual(tiles)) return true;
                FlowDeckStore.WriteAtomic(PathFor(profile), DeckProtocol.SerializeLayout(profile, tiles));
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>태블릿의 기본 배치(Android 0.2.0 Deck.kt defaults)를 PC 편집기 시작값으로 쓴다.</summary>
    internal static IReadOnlyList<DeckTile> Defaults(int profile)
    {
        var icons = DeckProtocol.Icons;
        var apps = new[]
        {
            new DeckTile("Chrome", icons[0], "launch", icons[0], 1),
            new DeckTile("탐색기", icons[1], "launch", icons[1], 1),
            new DeckTile("VS Code", icons[2], "launch", icons[2], 1),
            new DeckTile("터미널", icons[3], "launch", icons[3], 1),
            new DeckTile("메모장", icons[4], "launch", icons[4], 1),
            new DeckTile("계산기", icons[5], "launch", icons[5], 1),
        };
        var normal = new[]
        {
            new DeckTile("복사", "copy", "key", "Ctrl+C", 1),
            new DeckTile("붙여넣기", "paste", "key", "Ctrl+V", 1),
            new DeckTile("잘라내기", "cut", "key", "Ctrl+X", 1),
            new DeckTile("저장", "save", "key", "Ctrl+S", 1),
            new DeckTile("화면 캡처", "shot", "key", "Win+Shift+S", 1),
            new DeckTile("마이크", "mic", "mic", "", 1),
        };
        var dev = new[]
        {
            new DeckTile("명령 팔레트", "term", "key", "Ctrl+Shift+P", 1),
            new DeckTile("파일 찾기", "find", "key", "Ctrl+P", 1),
            new DeckTile("전체 검색", "find", "key", "Ctrl+Shift+F", 1),
            new DeckTile("실행", "play", "key", "F5", 1),
            new DeckTile("중단", "cut", "key", "Shift+F5", 1),
            new DeckTile("실행 취소", "back", "key", "Ctrl+Z", 1),
        };
        var music = new[]
        {
            new DeckTile("이전 곡", "music", "transport", "prev", 1),
            new DeckTile("재생 / 일시정지", "play", "transport", "toggle", 1),
            new DeckTile("다음 곡", "music", "transport", "next", 1),
            new DeckTile("음소거", "mute", "transport", "mute", 1),
            new DeckTile("볼륨 높이기", "music", "transport", "up", 1),
            new DeckTile("볼륨 낮추기", "music", "transport", "down", 1),
        };
        var baseTiles = profile == 1 ? dev : profile == 2 ? music : apps;
        var result = new List<DeckTile>(baseTiles.Length + normal.Length + 3);
        result.AddRange(baseTiles);
        result.AddRange(normal);
        result.Add(new DeckTile("재생", "media", "media", "", 2));
        result.Add(new DeckTile("볼륨", "volume", "volume", "", 3));
        result.Add(new DeckTile("집중 모드", "moon", "focus", "", 1));
        return result;
    }
}
