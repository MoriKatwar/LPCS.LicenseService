namespace LPCS.LicenseService.Engine
{
    // ══════════════════════════════════════════════════════════════════════════════
    // BIT SET
    //
    // Direct port of BitSet from LicenseOptimizer.Core.Engine.BitSet.
    // No changes. Used by the solver for O(1) coverage intersection checks.
    // ══════════════════════════════════════════════════════════════════════════════

    public sealed class BitSet
    {
        private readonly ulong[] _words;

        private BitSet(ulong[] words) => _words = words;

        public int WordCount => _words.Length;

        public static BitSet Create(int bitCount)
        {
            if (bitCount < 0) throw new ArgumentOutOfRangeException(nameof(bitCount));
            return new BitSet(new ulong[(bitCount + 63) / 64]);
        }

        public BitSet Clone()
        {
            var copy = new ulong[_words.Length];
            Array.Copy(_words, copy, _words.Length);
            return new BitSet(copy);
        }

        public void Set(int bitIndex)
        {
            if (bitIndex < 0) throw new ArgumentOutOfRangeException(nameof(bitIndex));
            _words[bitIndex >> 6] |= 1UL << (bitIndex & 63);
        }

        public bool Test(int idx)
        {
            int word = idx >> 6;
            int bit = idx & 63;
            if ((uint)word >= (uint)_words.Length) return false;
            return (_words[word] & (1UL << bit)) != 0;
        }

        public void OrWith(BitSet other)
        {
            EnsureSameLength(other);
            for (int i = 0; i < _words.Length; i++)
                _words[i] |= other._words[i];
        }

        public void AndNotWith(BitSet other)
        {
            EnsureSameLength(other);
            for (int i = 0; i < _words.Length; i++)
                _words[i] &= ~other._words[i];
        }

        public bool Covers(BitSet needed)
        {
            EnsureSameLength(needed);
            for (int i = 0; i < _words.Length; i++)
                if ((needed._words[i] & ~_words[i]) != 0) return false;
            return true;
        }

        public bool Intersects(BitSet other)
        {
            EnsureSameLength(other);
            for (int i = 0; i < _words.Length; i++)
                if ((_words[i] & other._words[i]) != 0) return true;
            return false;
        }

        /// <summary>Count of set bits (Hamming weight / popcount).</summary>
        public int PopCount()
        {
            int count = 0;
            foreach (var w in _words)
            {
                var x = w;
                while (x != 0) { count++; x &= x - 1; }  // Kernighan bit-count
            }
            return count;
        }

        /// <summary>Count of bits set in both this and <paramref name="other"/> (useful coverage).</summary>
        public int CountIntersect(BitSet other)
        {
            EnsureSameLength(other);
            int count = 0;
            for (int i = 0; i < _words.Length; i++)
            {
                var x = _words[i] & other._words[i];
                while (x != 0) { count++; x &= x - 1; }
            }
            return count;
        }

        public bool IsZero()
        {
            for (int i = 0; i < _words.Length; i++)
                if (_words[i] != 0) return false;
            return true;
        }

        private void EnsureSameLength(BitSet other)
        {
            if (other._words.Length != _words.Length)
                throw new InvalidOperationException(
                    $"BitSet length mismatch: {_words.Length} vs {other._words.Length}.");
        }
    }
}
