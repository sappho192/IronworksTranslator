namespace IronworksTranslator.Helpers.Extensions
{
    public static class StringExtension
    {
        public static string RemoveAfter(this string value, string character)
        {
            int index = value.IndexOf(character, StringComparison.Ordinal);
            if (index > 0)
            {
                value = value[..index];
            }
            return value;
        }

        public static string RemoveBefore(this string value, string character)
        {
            int index = value.IndexOf(character, StringComparison.Ordinal);
            if (index > 0)
            {
                value = value[(index + character.Length)..];
            }
            return value;
        }

        public static bool HasKorean(this string sentence)
        {
            // (Complete character || Consonant, Vowel)
            foreach (var ch in sentence)
            {
                if ((0xAC00 <= ch && ch <= 0xD7A3) || (0x3131 <= ch && ch <= 0x318E))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool HasJapanese(this string sentence)
        {
            // 0x3040 -> 0x309F === Hiragana, 0x30A0 -> 0x30FF === Katakana, 0x4E00 -> 0x9FBF === Kanji
            foreach (var ch in sentence)
            {
                if ((ch >= 0x3040 && ch <= 0x309F) || (ch >= 0x30A0 && ch <= 0x30FF) || (ch >= 0x4E00 && ch <= 0x9FBF))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool HasEnglish(this string sentence)
        {
            foreach (var ch in sentence)
            {
                if ((0x61 <= ch && ch <= 0x7A) || (0x41 <= ch && ch <= 0x5A))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
