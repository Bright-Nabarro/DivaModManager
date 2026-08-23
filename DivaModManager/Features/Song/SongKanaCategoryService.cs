using System;
using System.Text;

#nullable enable

namespace DivaModManager.Features.Song
{
    public readonly record struct SongKanaCategory(string Tag, int SortOrder);

    public static class SongKanaCategoryService
    {
        public const string OtherTag = "其他";

        private static readonly SongKanaCategory[] Categories =
        {
            new("あ", 0),
            new("か", 1),
            new("さ", 2),
            new("た", 3),
            new("な", 4),
            new("は", 5),
            new("ま", 6),
            new("や", 7),
            new("ら", 8),
            new("わ", 9),
        };

        private static readonly SongKanaCategory Other = new(OtherTag, Categories.Length);

        public static SongKanaCategory Classify(string? reading)
        {
            if (string.IsNullOrWhiteSpace(reading))
                return Other;

            var normalized = reading.Trim().Normalize(NormalizationForm.FormKC);
            if (normalized.Length == 0)
                return Other;

            var first = KatakanaToHiragana(normalized[0]);
            return first switch
            {
                'ぁ' or 'あ' or 'ぃ' or 'い' or 'ぅ' or 'う' or 'ぇ' or 'え' or 'ぉ' or 'お' or 'ゔ'
                    => Categories[0],
                'ゕ' or 'か' or 'が' or 'き' or 'ぎ' or 'く' or 'ぐ' or 'け' or 'げ' or 'こ' or 'ご'
                    => Categories[1],
                'さ' or 'ざ' or 'し' or 'じ' or 'す' or 'ず' or 'せ' or 'ぜ' or 'そ' or 'ぞ'
                    => Categories[2],
                'っ' or 'た' or 'だ' or 'ち' or 'ぢ' or 'つ' or 'づ' or 'て' or 'で' or 'と' or 'ど'
                    => Categories[3],
                'な' or 'に' or 'ぬ' or 'ね' or 'の'
                    => Categories[4],
                'は' or 'ば' or 'ぱ' or 'ひ' or 'び' or 'ぴ' or 'ふ' or 'ぶ' or 'ぷ'
                    or 'へ' or 'べ' or 'ぺ' or 'ほ' or 'ぼ' or 'ぽ'
                    => Categories[5],
                'ま' or 'み' or 'む' or 'め' or 'も'
                    => Categories[6],
                'ゃ' or 'や' or 'ゅ' or 'ゆ' or 'ょ' or 'よ'
                    => Categories[7],
                'ら' or 'り' or 'る' or 'れ' or 'ろ'
                    => Categories[8],
                'ゎ' or 'わ' or 'ゐ' or 'ゑ' or 'を' or 'ん' or 'ヷ' or 'ヸ' or 'ヹ' or 'ヺ'
                    => Categories[9],
                _ => ClassifyLatinInitial(first),
            };
        }

        private static SongKanaCategory ClassifyLatinInitial(char value)
        {
            return char.ToUpperInvariant(value) switch
            {
                'A' or 'E' or 'I' or 'O' or 'U' => Categories[0],
                'C' or 'G' or 'K' or 'Q' => Categories[1],
                'J' or 'S' or 'X' or 'Z' => Categories[2],
                'D' or 'T' => Categories[3],
                'N' => Categories[4],
                'B' or 'F' or 'H' or 'P' or 'V' => Categories[5],
                'M' => Categories[6],
                'Y' => Categories[7],
                'L' or 'R' => Categories[8],
                'W' => Categories[9],
                _ => Other,
            };
        }

        private static char KatakanaToHiragana(char value)
        {
            return value is >= 'ァ' and <= 'ヶ'
                ? (char)(value - 'ァ' + 'ぁ')
                : value;
        }
    }
}
