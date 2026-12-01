using System.Text;
using static KeelMatrix.ImageMetadataFilter.Operation;

namespace KeelMatrix.ImageMetadataFilter;

// RFC 5646 sections 2.1 and 2.2.9. Validate the wire syntax offline.
internal static class PngLanguageTag
{
    private static readonly HashSet<string> Grandfathered = new(StringComparer.OrdinalIgnoreCase)
    {
        "en-GB-oed", "i-ami", "i-bnn", "i-default", "i-enochian", "i-hak", "i-klingon",
        "i-lux", "i-mingo", "i-navajo", "i-pwn", "i-tao", "i-tay", "i-tsu",
        "sgn-BE-FR", "sgn-BE-NL", "sgn-CH-DE", "art-lojban", "cel-gaulish", "no-bok",
        "no-nyn", "zh-guoyu", "zh-hakka", "zh-min", "zh-min-nan", "zh-xiang"
    };

    internal static void Validate(byte[] bytes, int start, int end, CancellationToken token)
    {
        if (start == end) return;
        if (end - start <= 11 && Grandfathered.Contains(Encoding.ASCII.GetString(bytes, start, end - start))) return;
        Require(bytes[end - 1] != '-');
        int next = start, at = start, length = 0;
        bool letters = false, digits = false;
        void Advance()
        {
            token.ThrowIfCancellationRequested();
            at = next;
            letters = digits = true;
            while (next < end && bytes[next] != '-')
            {
                int value = bytes[next++];
                bool digit = value is >= '0' and <= '9';
                bool letter = (value | 32) is >= 'a' and <= 'z';
                Require(next - at <= 8 && (digit || letter));
                letters &= letter;
                digits &= digit;
            }
            length = next - at;
            Require(length != 0 || at == end);
            if (next < end) next++;
        }

        Advance();
        bool PrivateUse() => length == 1 && (bytes[at] | 32) == 'x';
        if (!PrivateUse())
        {
            Require(letters && length >= 2);
            bool extlang = length <= 3;
            Advance();
            if (extlang)
                for (int i = 0; i < 3 && length == 3 && letters; i++) Advance();
            if (length == 4 && letters) Advance(); // script
            if (length == 2 && letters || length == 3 && digits) Advance(); // region
            int variants = at, count = 0;
            while (length >= 5 || length == 4 && bytes[at] is >= (byte)'0' and <= (byte)'9')
            {
                count++;
                Advance();
            }
            if (count > 1) CheckDistinctVariants(bytes, variants, count, token);
            ulong singletons = 0;
            while (length == 1 && !PrivateUse())
            {
                int key = digits ? bytes[at] - '0' : (bytes[at] | 32) - 'a' + 10;
                ulong bit = 1UL << key;
                Require((singletons & bit) == 0);
                singletons |= bit;
                Advance();
                Require(length >= 2);
                do { Advance(); } while (length >= 2);
            }
        }
        if (PrivateUse())
        {
            Advance();
            Require(length > 0);
            while (length > 0) Advance();
        }
        Require(length == 0);
    }

    // Store only offsets, at most four bytes for each five source bytes. Sorting
    // avoids quadratic duplicate detection and allocating strings for long tags.
    private static void CheckDistinctVariants(byte[] bytes, int start, int count, CancellationToken token)
    {
        var offsets = new int[count];
        for (int i = 0; i < count; i++)
        {
            offsets[i] = start;
            while (bytes[start] != 0 && bytes[start] != '-') start++;
            start++;
        }
        int Compare(int left, int right)
        {
            while (true)
            {
                int a = bytes[left++], b = bytes[right++];
                a = a is 0 or '-' ? 0 : a | 32;
                b = b is 0 or '-' ? 0 : b | 32;
                if (a != b || a == 0) return a - b;
            }
        }
        token.ThrowIfCancellationRequested();
        Array.Sort(offsets, Compare);
        for (int i = 1; i < offsets.Length; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            Require(Compare(offsets[i - 1], offsets[i]) != 0);
        }
    }
}
